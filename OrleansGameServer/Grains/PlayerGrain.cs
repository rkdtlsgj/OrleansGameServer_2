using Orleans;
using OrleansGameServer.Services;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;
using OrleansGameServer.Data;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Grains;

public class PlayerGrain(PlayerService playerService, CharacterService characterService, BattleService battleService, StageService stageService, DungeonService dungeonService, TimeProvider timeProvider, FieldHuntRewardService fieldRewards, EquipmentService equipmentService) : Grain, IPlayerGrain
{
    private readonly FieldHuntSession _fieldHunt = new();
    private readonly DungeonCombatSession _dungeonCombat = new();
    private readonly YachtPlayerSession _yacht = new();
    private readonly HuntSkillState _huntSkill = new(timeProvider);

    // 입장 준비·복귀·종료도 같은 계정 큐에서 처리하여 늦은 신청이 종료를 추월하지 않게 한다.
    public Task<PlayerYachtResult> YachtAsync(Guid connectionId, long bindingVersion, YachtCommand command) =>
        _yacht.HandleAsync(new(this.GetPrimaryKey(), connectionId, bindingVersion), command, YachtMatcher(),
            roomId => GrainFactory.GetGrain<IYachtRoomGrain>(roomId), () => PrepareYachtAsync(connectionId, bindingVersion));

    public async Task<PlayerFieldHuntResult> FieldHuntAsync(Guid connectionId, long bindingVersion, Guid huntId, int attemptNumber, FieldHuntAction action, PlayerHuntControl? control = null)
    {
        if (action != FieldHuntAction.Stop && await YachtMatcher().IsBusyAsync(this.GetPrimaryKey()))
            return new(ErrorCode.YachtAlreadyInProgress, null);

        return await _fieldHunt.HandleAsync(this.GetPrimaryKey(), fieldRewards, connectionId, bindingVersion, huntId, attemptNumber, action,
            stage => battleService.StartFieldHuntAsync(this.GetPrimaryKey(), stage, timeProvider, CancellationToken.None, _huntSkill), control?.ToInfo());
    }

    private IYachtMatchmakingGrain YachtMatcher() => GrainFactory.GetGrain<IYachtMatchmakingGrain>(0);

    private async Task<ErrorCode> PrepareYachtAsync(Guid connectionId, long bindingVersion)
    {
        Guid accountId = this.GetPrimaryKey();

        if (await dungeonService.HasActiveRunAsync(accountId, CancellationToken.None))
            return ErrorCode.DungeonAlreadyInProgress;

        return await _fieldHunt.StopForYachtAsync(accountId, fieldRewards, connectionId, bindingVersion);
    }

    // 인증된 계정의 Grain 키로 현재 편성을 조회하고 결과만 계산한다.
    public async Task<PlayerBattleResult> SimulateBattleAsync(int monsterId)
    {
        if (await YachtMatcher().IsBusyAsync(this.GetPrimaryKey()))
            return new(ErrorCode.YachtAlreadyInProgress, null);

        BattleAttemptResult result = await battleService.SimulateAsync(this.GetPrimaryKey(), monsterId, CancellationToken.None);

        if (result.ErrorCode != ErrorCode.None)
            return new PlayerBattleResult(result.ErrorCode, null);

        BattleResult battle = result.Battle ?? throw new InvalidDataException("전투 계산 성공 결과가 없습니다.");
        var snapshot = new PlayerBattleSnapshot(monsterId, battle.Outcome, battle.Rounds, battle.PlayerHp, battle.EnemyHp);
        return new PlayerBattleResult(ErrorCode.None, snapshot);
    }

    // 이 Grain이 담당하는 계정 ID를 반환한다.
    public Task<Guid> GetPlayerIdAsync()
    {
        return Task.FromResult(this.GetPrimaryKey());
    }

    // 해당 계정의 재화를 조회한다.
    public Task<PlayerSnapshot?> GetPlayerAsync()
    {
        return playerService.GetOrCreateAsync(this.GetPrimaryKey(), CancellationToken.None);
    }

    // 해당 계정의 보유 캐릭터를 조회한다.
    public Task<PlayerCharacterSnapshot[]?> GetCharactersAsync()
    {
        return characterService.GetOrCreateAsync(this.GetPrimaryKey(), CancellationToken.None);
    }

    public Task<PlayerEquipmentResult> GetEquipmentAsync(Guid? afterEquipmentId) => equipmentService.GetAsync(this.GetPrimaryKey(), afterEquipmentId, CancellationToken.None);

    // 전투 시작과 장착 변경을 같은 계정 큐에서 처리한다. 연결 정보는 인증 문맥에서만 받는다.
    public async Task<PlayerCharacterEquipmentResult> SetCharacterEquipmentAsync(Guid connectionId, long bindingVersion, int characterId, Guid? weaponEquipmentId, Guid? armorEquipmentId, long expectedVersion)
    {
        ErrorCode ready = await PrepareEquipmentAsync(connectionId, bindingVersion);

        if (ready != ErrorCode.None)
            return new(ready, null);

        return await equipmentService.SetAsync(this.GetPrimaryKey(), characterId, weaponEquipmentId, armorEquipmentId, expectedVersion, CancellationToken.None);
    }

    public async Task<PlayerEquipmentActionResult> ProcessEquipmentAsync(Guid connectionId, long bindingVersion, Guid operationId,
        EquipmentAction action, Guid[] equipmentIds, int[] expectedLevels)
    {
        ErrorCode ready = await PrepareEquipmentAsync(connectionId, bindingVersion);

        if (ready != ErrorCode.None)
            return new(ready, null);

        return await equipmentService.ProcessAsync(this.GetPrimaryKey(), operationId, action, equipmentIds, expectedLevels, CancellationToken.None);
    }

    private async Task<ErrorCode> PrepareEquipmentAsync(Guid connectionId, long bindingVersion)
    {
        if (await YachtMatcher().IsBusyAsync(this.GetPrimaryKey()))
            return ErrorCode.YachtAlreadyInProgress;

        return await _fieldHunt.PrepareEquipmentAsync(this.GetPrimaryKey(), fieldRewards, connectionId, bindingVersion);
    }

    // 계정의 캐릭터를 승급한다.
    public Task<CharacterUpgradeResult> UpgradeCharacterStarAsync(int characterId, int expectedCurrentStar)
    {
        return characterService.UpgradeStarAsync(this.GetPrimaryKey(), characterId, expectedCurrentStar, CancellationToken.None);
    }

    // 캐릭터 뽑기를 요청한다.
    public Task<CharacterAcquisitionResult> DrawCharacterAsync(Guid drawId)
    {
        return characterService.DrawAsync(this.GetPrimaryKey(), drawId, CancellationToken.None);
    }

    // 캐릭터 선택 교환을 요청한다.
    public Task<CharacterAcquisitionResult> ExchangeCharacterAsync(Guid exchangeId, int characterId)
    {
        return characterService.ExchangeAsync(this.GetPrimaryKey(), exchangeId, characterId, CancellationToken.None);
    }

    // 이 Grain이 담당하는 계정의 편성을 조회한다.
    public Task<PlayerFormationResult> GetFormationAsync() => characterService.GetFormationAsync(this.GetPrimaryKey(), CancellationToken.None);

    // 클라이언트의 기대 버전과 함께 편성 전체를 저장한다.
    public Task<PlayerFormationResult> SetFormationAsync(int mainCharacterId, int? subCharacter1Id, int? subCharacter2Id, long expectedVersion) => characterService.SetFormationAsync(this.GetPrimaryKey(), mainCharacterId, subCharacter1Id, subCharacter2Id, expectedVersion, CancellationToken.None);


    // 인증된 계정의 진행도와 서버의 스테이지 기준 정보를 함께 전달한다.
    public async Task<PlayerStagesResult> GetStagesAsync()
    {
        StageProgressResult result = await stageService.GetProgressAsync(this.GetPrimaryKey(), CancellationToken.None);

        if (result.ErrorCode != ErrorCode.None)
            return new PlayerStagesResult(result.ErrorCode, null);

        StageProgressSnapshot progress = result.Progress ?? throw new InvalidDataException("성공한 스테이지 조회에 진행도가 없습니다.");
        return new PlayerStagesResult(ErrorCode.None, CreateStagesSnapshot(progress));
    }

    // 연결이 끊겨도 이미 시작한 저장을 연결 취소 토큰으로 중단하지 않는다.
    public async Task<PlayerStageBattleResult> BattleStageAsync(Guid operationId, int stageId)
    {
        if (await YachtMatcher().IsBusyAsync(this.GetPrimaryKey()))
            return new(ErrorCode.YachtAlreadyInProgress, null);

        StageBattleAttemptResult result = await stageService.BattleAsync(this.GetPrimaryKey(), operationId, stageId, CancellationToken.None);

        if (result.ErrorCode != ErrorCode.None)
            return new PlayerStageBattleResult(result.ErrorCode, null);

        StageBattleSnapshot battle = result.Battle ?? throw new InvalidDataException("성공한 스테이지 전투 결과가 없습니다.");
        var snapshot = new PlayerStageBattleSnapshot(battle.OperationId, battle.StageId, battle.MonsterId, battle.Outcome, battle.Rounds, battle.PlayerHp, battle.EnemyHp, battle.IsFirstClear, battle.GoldGranted, battle.ElifGranted, battle.HighestClearedStageId, battle.CreatedAtUtc, battle.NextBattleAtUtc);
        return new PlayerStageBattleResult(ErrorCode.None, snapshot);
    }

    // 입장 저장은 연결 취소와 분리하고, 계정은 항상 이 Grain의 키를 사용한다.
    public async Task<PlayerDungeonAdmissionResult> EnterDungeonAsync(Guid runId, Guid connectionId, int dungeonId)
    {
        Guid accountId = this.GetPrimaryKey();

        if (await YachtMatcher().IsBusyAsync(accountId))
            return new(ErrorCode.YachtAlreadyInProgress, null);

        DungeonAdmissionResult result = await _fieldHunt.EnterDungeonAsync(accountId, fieldRewards,
            () => dungeonService.EnterAsync(accountId, runId, connectionId, dungeonId, CancellationToken.None));

        if (result.ErrorCode != ErrorCode.None)
            return new PlayerDungeonAdmissionResult(result.ErrorCode, null);

        DungeonAdmission run = result.Run ?? throw new InvalidDataException("던전 입장 성공 기록이 없습니다.");
        var snapshot = new PlayerDungeonAdmissionSnapshot(run.RunId, run.DungeonId, ToDungeonStatus(run.Status), run.StarCandyPaid, run.TicketsPaid, run.GoldOnClear, run.ElifOnClear)
        {
            EquipmentDefinitionId = run.EquipmentDefinitionId,
            EquipmentName = run.EquipmentDefinitionId is int definitionId ? EquipmentCatalog.Find(definitionId)?.Name : null
        };
        return new PlayerDungeonAdmissionResult(ErrorCode.None, snapshot);
    }

    // 첫 요청은 서버 시계를 시작하고, 이후 요청은 같은 전투의 경과만 확인한다.
    public async Task<PlayerDungeonSettlementResult> BattleDungeonAsync(Guid runId, Guid connectionId, PlayerHuntControl? control = null)
    {
        bool hadCombat = _dungeonCombat.Current != null;
        DungeonBattleUpdate result = await dungeonService.BattleAsync(this.GetPrimaryKey(), runId, connectionId, _dungeonCombat, CancellationToken.None, control?.ToInfo(), _huntSkill);

        // 연결된 클라이언트가 다음 조회를 늦춰도 Grain 유휴 수집으로 같은 전투가 재시작되지 않는다.
        if (hadCombat != (_dungeonCombat.Current != null))
            DelayDeactivation(_dungeonCombat.Current == null ? TimeSpan.Zero : Timeout.InfiniteTimeSpan);

        if (result.ErrorCode != ErrorCode.None)
            return new PlayerDungeonSettlementResult(result.ErrorCode, null);

        DungeonCombat? combat = result.Combat;
        PlayerDungeonSettlementSnapshot snapshot;
        if (result.Settlement != null)
            snapshot = ToDungeonSettlementSnapshot(result.Settlement);
        else if (combat != null)
            snapshot = new(runId, combat.DungeonId, DungeonStatus.InProgress, 0, 0, 0, 0);
        else
            throw new InvalidDataException("성공한 던전 요청에 전투와 영수증이 모두 없습니다.");

        if (combat != null)
        {
            var state = new PlayerDungeonCombatSnapshot(combat.MainCharacterId, combat.MonsterId, combat.PlayerPositionMm, combat.MonsterPositionMm,
                combat.PlayerHp, combat.PlayerMaxHp, combat.MonsterHp, combat.MonsterMaxHp)
            {
                TargetSlot = combat.TargetSlot,
                AliveMonsters = combat.AliveMonsters,
                PlayerHeightMm = combat.PlayerHeightMm,
                MonsterHeightMm = combat.MonsterHeightMm,
                IsAirborne = combat.IsAirborne,
                Platforms = combat.Platforms,
                AutoHunt = combat.AutoHunt,
                MonsterAttackSequence = combat.MonsterAttackSequence,
                LastAttackerSlot = combat.LastAttackerSlot,
                LastMonsterHit = combat.LastMonsterHit,
                LastMonsterHits = combat.LastMonsterHits,
                RecentMonsterHits = combat.RecentMonsterHits,
                SkillCooldownRemainingMs = combat.SkillCooldownRemainingMs
            };
            snapshot = snapshot with { Combat = state };
        }

        return new PlayerDungeonSettlementResult(ErrorCode.None, snapshot);
    }

    public async Task<PlayerDungeonSettlementResult> ResolveDungeonAsync(Guid runId, Guid connectionId, int dungeonId)
    {
        DungeonSettlementResult result = await dungeonService.ResolveAsync(this.GetPrimaryKey(), runId, connectionId, dungeonId, CancellationToken.None);

        if (result.ErrorCode is ErrorCode.None or ErrorCode.DungeonRunNotFound or ErrorCode.NotAuthenticated)
            ReleaseDungeonCombat(runId);

        return ToDungeonSettlementResult(result);
    }

    public async Task<PlayerDungeonSettlementResult> DisconnectDungeonAsync(Guid runId, Guid connectionId)
    {
        try
        {
            DungeonSettlementResult result = await dungeonService.FinishAsync(this.GetPrimaryKey(), runId, connectionId, DungeonEndReason.Disconnected, CancellationToken.None);
            return ToDungeonSettlementResult(result);
        }
        finally
        {
            // 연결이 끝나면 메모리 전투도 끝난다. 환불 저장에 실패한 판은 재접속 시 DB 기록으로 복구한다.
            if (_dungeonCombat.Current?.ConnectionId == connectionId)
                ReleaseDungeonCombat(runId);
        }
    }

    private void ReleaseDungeonCombat(Guid runId)
    {
        if (_dungeonCombat.Current?.RunId != runId)
            return;

        _dungeonCombat.Clear(runId);
        DelayDeactivation(TimeSpan.Zero);
    }

    private static PlayerDungeonSettlementResult ToDungeonSettlementResult(DungeonSettlementResult result)
    {
        if (result.ErrorCode != ErrorCode.None)
            return new PlayerDungeonSettlementResult(result.ErrorCode, null);

        DungeonSettlement settlement = result.Settlement ?? throw new InvalidDataException("던전 정산 성공 기록이 없습니다.");
        return new PlayerDungeonSettlementResult(ErrorCode.None, ToDungeonSettlementSnapshot(settlement));
    }

    private static PlayerDungeonSettlementSnapshot ToDungeonSettlementSnapshot(DungeonSettlement settlement)
    {
        if (settlement.Status is not (DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled))
            throw new InvalidDataException("던전 종료 상태가 확정되지 않았습니다.");

        return new PlayerDungeonSettlementSnapshot(settlement.RunId, settlement.DungeonId, ToDungeonStatus(settlement.Status), settlement.GoldGranted, settlement.ElifGranted, settlement.StarCandyRefunded, settlement.TicketsRefunded)
        {
            EquipmentDefinitionId = settlement.EquipmentDefinitionId,
            EquipmentId = settlement.EquipmentId
        };
    }

    private static DungeonStatus ToDungeonStatus(DungeonRunStatus status)
    {
        if (status is not (DungeonRunStatus.InProgress or DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled))
            throw new InvalidDataException("알 수 없는 던전 상태입니다.");

        return (DungeonStatus)status;
    }
    // 순서대로 진행하는 규칙에 따라 각 스테이지의 해금·클리어 여부를 표시한다.
    private static PlayerStagesSnapshot CreateStagesSnapshot(StageProgressSnapshot progress)
    {
        PlayerStageSnapshot[] stages = Enumerable.Range(1, StageCatalog.Count).Select(id =>
        {
            StageDefinition stage = StageCatalog.Find(id) ?? throw new InvalidDataException("스테이지 기준 정보가 없습니다.");
            return new PlayerStageSnapshot(stage.Id, stage.Name, stage.BossMonsterId, stage.GoldReward, stage.FirstClearElifReward,
             stage.Id <= (long)progress.HighestClearedStageId + 1, stage.Id <= progress.HighestClearedStageId);
        }).ToArray();
        return new PlayerStagesSnapshot(progress.HighestClearedStageId, progress.NextBattleAtUtc, stages)
        {
            FieldHuntHighestClearedStageId = progress.FieldHuntHighestClearedStageId
        };
    }
}
