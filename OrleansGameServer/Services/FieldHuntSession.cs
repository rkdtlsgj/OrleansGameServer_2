using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

// 한 계정의 PlayerGrain이 한 번에 한 요청씩 처리한다. 판 번호는 서버에서만 증가시킨다.
internal sealed class FieldHuntSession
{
    private Guid _connectionId;
    private long _bindingVersion;
    private Guid _huntId;
    private int _attemptNumber;
    private FieldHuntCombat? _combat;
    private bool _stopped;
    private int _highestCleared;
    private PlayerFieldHuntClear? _lastClear;

    internal async Task<PlayerFieldHuntResult> HandleAsync(Guid accountId, IFieldHuntRewardStore rewards,
        Guid connectionId, long bindingVersion, Guid huntId, int attemptNumber, FieldHuntAction action,
        Func<FieldHuntStage, Task<(ErrorCode ErrorCode, FieldHuntCombat? Combat)>> startCombat, HuntControlInfo? control = null)
    {
        if (connectionId == Guid.Empty || bindingVersion <= 0 || huntId == Guid.Empty || attemptNumber < 1 || !Enum.IsDefined(action))
            return new(ErrorCode.InvalidStageRequest, null);

        if (action == FieldHuntAction.Start && attemptNumber != 1)
            return new(ErrorCode.InvalidStageRequest, null);

        if (!HuntControlValidation.IsValid(control))
            return new(ErrorCode.InvalidStageRequest, null);

        if (action == FieldHuntAction.Start && huntId != _huntId)
        {
            // 교체 전에 인증된 Start가 Grain에 늦게 도착해도 새 연결의 사냥은 유지한다.
            if (bindingVersion < _bindingVersion || (bindingVersion == _bindingVersion && (_connectionId != connectionId || !_stopped)))
                return new(ErrorCode.StageBattleRequestConflict, null);

            // 커밋 결과를 받지 못한 직후 새로 로그인해도 이전 승리를 먼저 확인한다.
            ErrorCode pending = await SettleClearAsync(accountId, rewards);

            if (pending != ErrorCode.None)
                return new(pending, null);

            var recorded = await rewards.FindReceiptAsync(accountId, huntId, null, CancellationToken.None);

            if (recorded is not null)
                return new(ErrorCode.StageBattleRequestConflict, null);

            int highest = await rewards.GetHighestClearedStageIdAsync(accountId, CancellationToken.None);

            if (highest < 0 || highest > FieldHuntCatalog.Count)
                throw new InvalidDataException("저장된 필드 사냥 진행도가 범위를 벗어났습니다.");

            var started = await startCombat(GetStage(Math.Min(highest + 1, FieldHuntCatalog.Count)));

            if (started.ErrorCode != ErrorCode.None)
                return new(started.ErrorCode, null);

            _combat = started.Combat ?? throw new InvalidDataException("시작한 필드 사냥 정보가 없습니다.");
            _connectionId = connectionId;
            _bindingVersion = bindingVersion;
            _huntId = huntId;
            _attemptNumber = 1;
            _stopped = false;
            _highestCleared = highest;
            _lastClear = null;
        }

        bool ownsHunt = _combat is not null && _huntId == huntId && _connectionId == connectionId && bindingVersion == _bindingVersion;
        bool readsReceipt = action is FieldHuntAction.Poll or FieldHuntAction.Stop;

        if (readsReceipt && bindingVersion >= _bindingVersion && (!ownsHunt || (action == FieldHuntAction.Poll && attemptNumber < _attemptNumber)))
        {
            var recorded = await rewards.FindReceiptAsync(accountId, huntId, attemptNumber, CancellationToken.None);

            if (recorded is not null)
                return Restore(recorded, action == FieldHuntAction.Stop ? FieldHuntStatus.Stopped : FieldHuntStatus.Cleared);
        }

        if (!ownsHunt || _combat is null)
            return new(ErrorCode.StageBattleRequestConflict, null);

        // 응답이 유실된 Next는 새 판을 다시 만들지 않고 이미 넘어간 판을 조회한다.
        bool replayNext = action == FieldHuntAction.Next && attemptNumber == _attemptNumber - 1;

        if (action != FieldHuntAction.Start && !replayNext && attemptNumber != _attemptNumber)
            return new(ErrorCode.StageBattleRequestConflict, null);

        // 늦은 Start·Next 재전송의 입력을 현재 판에 적용하지 않는다.
        if (control is not null && !_stopped && !replayNext && attemptNumber == _attemptNumber && action != FieldHuntAction.Next && action != FieldHuntAction.Stop)
            _combat.ApplyControl(control);

        ErrorCode settled = await AdvanceAndSettleAsync(accountId, rewards);

        if (settled != ErrorCode.None)
            return new(settled, null);

        if (action == FieldHuntAction.Stop)
            _stopped = true;

        if (action == FieldHuntAction.Next && !replayNext)
        {
            FieldHuntAttempt previous = _combat.Attempt;

            if (_stopped || (!previous.IsFailed && !previous.IsCleared) || _attemptNumber == int.MaxValue)
                return new(ErrorCode.StageBattleRequestConflict, null);

            if (previous.IsFailed)
            {
                _combat = _combat.Restart();
            }
            else
            {
                var started = await startCombat(GetStage(previous.NextStageId(FieldHuntCatalog.Count)));

                if (started.ErrorCode != ErrorCode.None)
                    return new(started.ErrorCode, null);

                _combat = started.Combat ?? throw new InvalidDataException("다음 필드 사냥 정보가 없습니다.");
            }

            _attemptNumber++;

            if (control is not null)
                _combat.ApplyControl(control);
        }

        return new(ErrorCode.None, Snapshot(_combat));
    }

    // 입장 시점까지의 필드 승리는 먼저 지급한다. 입장이 확정되거나 결과를 잃으면 그 시점에서 사냥을 중지한다.
    internal async Task<DungeonAdmissionResult> EnterDungeonAsync(Guid accountId, IFieldHuntRewardStore rewards, Func<Task<DungeonAdmissionResult>> enter)
    {
        if (_combat is null || _stopped)
            return await enter();

        ErrorCode settled = await AdvanceAndSettleAsync(accountId, rewards);

        if (settled != ErrorCode.None)
            return new(settled, null);

        _stopped = true;
        DungeonAdmissionResult result = await enter();

        // 명확한 거절이나 이미 종료된 던전의 재조회는 현재 필드 사냥을 이어 간다.
        if (result.ErrorCode == ErrorCode.None)
            _stopped = result.Run?.Status is not (DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled);
        else
            _stopped = result.ErrorCode == ErrorCode.DungeonAlreadyInProgress;

        return result;
    }

    // 야추 신청 전에 승리 보상을 확정하고, 이전 연결의 늦은 사냥 요청도 막는다.
    internal async Task<ErrorCode> StopForYachtAsync(Guid accountId, IFieldHuntRewardStore rewards, Guid connectionId, long bindingVersion)
    {
        if (connectionId == Guid.Empty || bindingVersion <= 0)
            return ErrorCode.InvalidStageRequest;

        if (bindingVersion < _bindingVersion || (bindingVersion == _bindingVersion && connectionId != _connectionId))
            return ErrorCode.StageBattleRequestConflict;

        ErrorCode settled = await AdvanceAndSettleAsync(accountId, rewards);

        if (settled != ErrorCode.None)
            return settled;

        _connectionId = connectionId;
        _bindingVersion = bindingVersion;
        _stopped = true;
        return ErrorCode.None;
    }

    private Task<ErrorCode> AdvanceAndSettleAsync(Guid accountId, IFieldHuntRewardStore rewards)
    {
        if (_combat is null || _stopped)
            return Task.FromResult(ErrorCode.None);

        _combat.Update();
        return SettleClearAsync(accountId, rewards);
    }

    // 현재 연결은 사냥을 중지한 뒤 장착한다. 재접속은 이전 사냥의 승리부터 정산한다.
    internal async Task<ErrorCode> PrepareEquipmentAsync(Guid accountId, IFieldHuntRewardStore rewards, Guid connectionId, long bindingVersion)
    {
        if (connectionId == Guid.Empty || bindingVersion <= 0)
            return ErrorCode.InvalidEquipmentRequest;

        if (bindingVersion < _bindingVersion || (bindingVersion == _bindingVersion && connectionId != _connectionId))
            return ErrorCode.EquipmentStaleConnection;

        if (bindingVersion == _bindingVersion && _combat is not null && !_stopped)
            return ErrorCode.FieldHuntInProgress;

        ErrorCode settled = await AdvanceAndSettleAsync(accountId, rewards);

        if (settled != ErrorCode.None)
            return settled;

        _connectionId = connectionId;
        _bindingVersion = bindingVersion;
        _stopped = true;
        return ErrorCode.None;
    }

    // 승리를 처음 관측한 요청(중지 포함)이 지급을 확정한다. 실패하면 판 번호와 영수증을 그대로 둔다.
    private async Task<ErrorCode> SettleClearAsync(Guid accountId, IFieldHuntRewardStore rewards)
    {
        if (_combat is null || !_combat.Attempt.IsCleared || _lastClear?.AttemptNumber == _attemptNumber)
            return ErrorCode.None;

        var result = await rewards.SettleAsync(accountId, Snapshot(_combat), CancellationToken.None);

        if (result.ErrorCode != ErrorCode.None)
            return result.ErrorCode;

        var receipt = result.Receipt ?? throw new InvalidDataException("필드 승리 정산 영수증이 없습니다.");
        _lastClear = ToClear(receipt);
        _highestCleared = receipt.HighestClearedStageId;
        return ErrorCode.None;
    }

    private static PlayerFieldHuntClear ToClear(FieldHuntClearReceipt receipt) =>
        new(receipt.HuntId, receipt.AttemptNumber, receipt.StageId, receipt.IsFirstClear, receipt.GoldGranted, receipt.ElifGranted);

    // 종료된 판은 저장 당시 결과만 반환한다. 현재 사냥과 지갑에는 손대지 않는다.
    private static PlayerFieldHuntResult Restore(FieldHuntClearReceipt receipt, FieldHuntStatus status) =>
        new(ErrorCode.None, new PlayerFieldHuntSnapshot(receipt.HuntId, receipt.AttemptNumber, receipt.StageId, receipt.StageName, status,
            receipt.PlayerHp, receipt.PlayerMaxHp, receipt.PlayerPositionMm, 0, false, null, null, 0)
        {
            HighestClearedStageId = receipt.HighestClearedStageId, LastClear = ToClear(receipt)
        });

    private static FieldHuntStage GetStage(int id) =>
        FieldHuntCatalog.Find(id) ?? throw new InvalidDataException("필드 사냥 스테이지가 없습니다.");

    private PlayerFieldHuntSnapshot Snapshot(FieldHuntCombat combat)
    {
        FieldHuntAttempt attempt = combat.Attempt;
        FieldHuntStatus status = FieldHuntStatus.Active;

        if (_stopped)
            status = FieldHuntStatus.Stopped;
        else if (attempt.IsFailed)
            status = FieldHuntStatus.Defeated;
        else if (attempt.IsCleared)
            status = FieldHuntStatus.Cleared;

        int? targetSlot = status == FieldHuntStatus.Active ? combat.TargetSlot : null;
        int? monsterId = attempt.BossActive ? attempt.Stage.BossMonsterId : attempt.Stage.FieldMonsterId;

        if (targetSlot is null)
            monsterId = null;

        return new(_huntId, _attemptNumber, attempt.Stage.Id, attempt.Stage.Name, status,
            combat.PlayerHp, combat.PlayerMaxHp, combat.PlayerPositionMm, attempt.RemainingFieldMonsters,
            status == FieldHuntStatus.Active && attempt.BossActive, targetSlot, monsterId, targetSlot.HasValue ? combat.TargetHp : 0)
        {
            HighestClearedStageId = _highestCleared, LastClear = _lastClear,
            PlayerHeightMm = combat.PlayerHeightMm, IsAirborne = combat.IsAirborne, Platforms = combat.Platforms, AutoHunt = combat.AutoHunt,
            MonsterAttackSequence = combat.MonsterAttackSequence, LastAttackerSlot = combat.LastAttackerSlot,
            LastMonsterHit = combat.LastMonsterHit,
            LastMonsterHits = combat.LastMonsterHits,
            RecentMonsterHits = combat.RecentMonsterHits,
            SkillCooldownRemainingMs = combat.SkillCooldownRemainingMs,
            AliveMonsters = status == FieldHuntStatus.Active ? combat.AliveMonsters : []
        };
    }
}
