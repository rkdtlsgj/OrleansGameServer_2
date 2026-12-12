using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Data;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

internal sealed record DungeonAdmission(Guid RunId, int DungeonId, DungeonRunStatus Status, long StarCandyPaid, long TicketsPaid, long GoldOnClear, long ElifOnClear)
{
    public int? EquipmentDefinitionId { get; init; }
}
internal sealed record DungeonAdmissionResult(ErrorCode ErrorCode, DungeonAdmission? Run);

internal sealed record DungeonSettlement(Guid RunId, int DungeonId, DungeonRunStatus Status, long GoldGranted, long ElifGranted, long StarCandyRefunded, long TicketsRefunded)
{
    public int? EquipmentDefinitionId { get; init; }
    public Guid? EquipmentId { get; init; }

    // 입장 당시 금액과 확정된 상태를 사용하므로 나중에 조회해도 같은 정산 내역을 반환한다.
    internal static DungeonSettlement FromRun(DungeonRun run) => run.Status switch
    {
        DungeonRunStatus.Cleared => new(run.RunId, run.DungeonId, run.Status, run.GoldOnClear, run.ElifOnClear, 0, 0),
        DungeonRunStatus.Refunded => new(run.RunId, run.DungeonId, run.Status, 0, 0, run.StarCandyPaid, run.TicketsPaid),
        DungeonRunStatus.Canceled => new(run.RunId, run.DungeonId, run.Status, 0, 0, 0, 0),
        _ => throw new InvalidDataException("종료 상태가 확정되지 않은 던전입니다.")
    };
}

internal sealed record DungeonSettlementResult(ErrorCode ErrorCode, DungeonSettlement? Settlement);

public sealed class DungeonService
{
    private readonly IDbContextFactory<GameDbContext> _dbContextFactory;
    private readonly TimeProvider _timeProvider;

    public DungeonService(IDbContextFactory<GameDbContext> dbContextFactory, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _dbContextFactory = dbContextFactory;
        _timeProvider = timeProvider;
    }

    internal async Task<bool> HasActiveRunAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await HasActiveRunAsync(db, accountId, cancellationToken);
    }

    // accountId와 connectionId는 인증된 서버 연결에서 받는다. 입장비와 진행 기록을 함께 확정한다.
    internal async Task<DungeonAdmissionResult> EnterAsync(Guid accountId, Guid runId, Guid connectionId, int dungeonId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (accountId == Guid.Empty)
            return new(ErrorCode.NotAuthenticated, null);

        if (runId == Guid.Empty || connectionId == Guid.Empty || dungeonId <= 0)
            return new(ErrorCode.InvalidDungeonRequest, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // 지갑을 만들기 전에도 같은 계정의 입장을 한 건씩 처리한다.
        Account? account = await StageService.LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new(ErrorCode.NotAuthenticated, null);

        // 재전송은 당시 입장 기록을 우선한다. 새 연결로 진행 중인 판의 소유권을 옮기지 않는다.
        DungeonRun? previous = await db.DungeonRuns.AsNoTracking().SingleOrDefaultAsync(x => x.AccountId == accountId && x.RunId == runId, cancellationToken);

        if (previous is not null)
        {
            if (previous.DungeonId != dungeonId)
                return new(ErrorCode.DungeonRunConflict, null);

            if (previous.Status == DungeonRunStatus.InProgress && previous.ConnectionId != connectionId)
                return new(ErrorCode.DungeonAlreadyInProgress, null);

            return Success(previous);
        }

        DungeonDefinition? dungeon = DungeonCatalog.Find(dungeonId);

        if (dungeon is null)
            return new(ErrorCode.DungeonNotFound, null);

        bool hasActiveRun = await HasActiveRunAsync(db, accountId, cancellationToken);

        if (hasActiveRun)
            return new(ErrorCode.DungeonAlreadyInProgress, null);

        // 전투할 편성이 준비된 경우에만 입장 재화를 차감한다.
        var formation = await CharacterService.ReadFormationAsync(db, account, cancellationToken);

        if (formation.ErrorCode != ErrorCode.None)
            return new(formation.ErrorCode, null);

        PlayerWallet wallet = await PlayerService.LockOrCreateWalletAsync(db, accountId, cancellationToken)
            ?? throw new InvalidDataException("잠근 계정의 지갑을 찾을 수 없습니다.");
        WalletRecharge.Apply(wallet, _timeProvider.GetUtcNow());

        DungeonEntryStatus status = DungeonRules.Enter(wallet, dungeon, runId, connectionId, null, out DungeonRun? entered);

        if (status == DungeonEntryStatus.NotEnoughStarCandy)
            return new(ErrorCode.NotEnoughStarCandy, null);

        if (status == DungeonEntryStatus.NotEnoughDungeonTicket)
            return new(ErrorCode.NotEnoughDungeonTicket, null);

        if (status != DungeonEntryStatus.Entered || entered is null)
            throw new InvalidDataException("입장 성공 기록을 만들 수 없습니다.");

        db.DungeonRuns.Add(entered);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Success(entered);
    }

    // 첫 요청은 전투를 시작한다. 이후 같은 연결의 조회는 서버 경과 시간만큼 전투를 진행한다.
    internal async Task<DungeonBattleUpdate> BattleAsync(Guid accountId, Guid runId, Guid connectionId,
        DungeonCombatSession session, CancellationToken cancellationToken, HuntControlInfo? control = null, HuntSkillState? skillState = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (accountId == Guid.Empty)
            return new(ErrorCode.NotAuthenticated, null, null);

        if (runId == Guid.Empty || connectionId == Guid.Empty || !HuntControlValidation.IsValid(control))
            return new(ErrorCode.InvalidDungeonRequest, null, null);

        DungeonCombat? combat = session.Current;

        if (combat is null || combat.RunId != runId || combat.ConnectionId != connectionId || combat.AccountId != accountId)
        {
            DungeonBattleUpdate started = await ReadOrFinishAsync(accountId, runId, connectionId, null, cancellationToken, skillState);

            if (started.Combat is not null)
            {
                session.Current = started.Combat;

                if (control is not null)
                    started.Combat.ApplyControl(control);
            }

            return started;
        }

        if (control is not null)
            combat.ApplyControl(control);

        combat.Update();

        if (combat.PlayerHp > 0 && combat.TargetSlot.HasValue)
            return new(ErrorCode.None, combat, null);

        DungeonEndReason reason = combat.PlayerHp == 0 ? DungeonEndReason.Defeat : DungeonEndReason.Victory;
        DungeonBattleUpdate finished = await ReadOrFinishAsync(accountId, runId, connectionId, reason, cancellationToken);

        if (finished.Settlement is null)
            return finished;

        // 커밋 실패 시 위 호출이 예외를 던지므로 다음 조회가 같은 종료 상태로 정산을 재시도한다.
        session.Clear(runId);
        DungeonRunStatus expected = reason == DungeonEndReason.Victory ? DungeonRunStatus.Cleared : DungeonRunStatus.Refunded;
        return finished.Settlement.Status == expected ? finished with { Combat = combat } : finished;
    }

    // reason은 서버의 연결 종료 처리 등 내부 호출에서만 전달한다.
    internal async Task<DungeonSettlementResult> FinishAsync(Guid accountId, Guid runId, Guid connectionId,
        DungeonEndReason reason, CancellationToken cancellationToken)
    {
        DungeonBattleUpdate finished = await ReadOrFinishAsync(accountId, runId, connectionId, reason, cancellationToken);
        return new(finished.ErrorCode, finished.Settlement);
    }

    // accountId와 connectionId는 인증된 서버 연결에서 전달한다.
    internal async Task<DungeonSettlementResult> ResolveAsync(
        Guid accountId, Guid runId, Guid connectionId, int dungeonId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (accountId == Guid.Empty)
            return new(ErrorCode.NotAuthenticated, null);

        if (runId == Guid.Empty || connectionId == Guid.Empty || dungeonId <= 0)
            return new(ErrorCode.InvalidDungeonRequest, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Account? account = await StageService.LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new(ErrorCode.NotAuthenticated, null);

        DungeonRun? run = await db.DungeonRuns.SingleOrDefaultAsync(
            x => x.AccountId == accountId && x.RunId == runId, cancellationToken);

        if (run is null)
        {
            // 기록이 없어도 취소를 저장해야 늦게 도착한 같은 입장을 막을 수 있다.
            run = new DungeonRun
            {
                AccountId = accountId,
                RunId = runId,
                ConnectionId = connectionId,
                DungeonId = dungeonId,
                Status = DungeonRunStatus.Canceled
            };

            db.DungeonRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(ErrorCode.None, DungeonSettlement.FromRun(run));
        }

        if (run.DungeonId != dungeonId)
            return new(ErrorCode.DungeonRunConflict, null);

        if (run.Status is DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled)
            return new(ErrorCode.None, await ReadSettlementAsync(db, run, cancellationToken));

        if (run.Status != DungeonRunStatus.InProgress)
            throw new InvalidDataException("잘못된 던전 진행 상태입니다.");

        // 현재 연결에서 진행 중인 판은 재접속으로 남은 기록이 아니다.
        if (run.ConnectionId == connectionId)
            return new(ErrorCode.DungeonAlreadyInProgress, null);

        PlayerWallet wallet = await db.PlayerWallets
            .FromSqlInterpolated($"SELECT * FROM player_wallets WHERE account_id = {accountId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new InvalidDataException("던전 입장 시 차감한 지갑이 없습니다.");

        WalletRecharge.Apply(wallet, _timeProvider.GetUtcNow());

        // 입장 당시의 연결 ID를 사용해 기존 판을 정산한다.
        if (!DungeonRules.Finish(wallet, run, run.ConnectionId, DungeonEndReason.Disconnected))
            throw new InvalidDataException("미확정 던전의 환불을 처리할 수 없습니다.");

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(ErrorCode.None, DungeonSettlement.FromRun(run));
    }

    // 전투와 연결 종료가 같은 계정 잠금과 정산 경로를 사용한다.
    private async Task<DungeonBattleUpdate> ReadOrFinishAsync(Guid accountId, Guid runId, Guid connectionId,
        DungeonEndReason? reason, CancellationToken cancellationToken, HuntSkillState? skillState = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (accountId == Guid.Empty)
            return new(ErrorCode.NotAuthenticated, null, null);

        if (runId == Guid.Empty || connectionId == Guid.Empty ||
            reason is not (null or DungeonEndReason.Victory or DungeonEndReason.Defeat or DungeonEndReason.Disconnected))
            return new(ErrorCode.InvalidDungeonRequest, null, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Account? account = await StageService.LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new(ErrorCode.NotAuthenticated, null, null);

        // 입장 ID를 함께 확인해야 늦은 종료 통지가 같은 계정의 다음 판을 환불하지 않는다.
        DungeonRun? run = await db.DungeonRuns.SingleOrDefaultAsync(x => x.AccountId == accountId && x.RunId == runId, cancellationToken);

        if (run is null)
            return new(ErrorCode.DungeonRunNotFound, null, null);

        if (run.Status is DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled)
            return new(ErrorCode.None, null, await ReadSettlementAsync(db, run, cancellationToken));

        if (run.ConnectionId != connectionId)
            return new(ErrorCode.DungeonConnectionMismatch, null, null);

        if (reason is null)
        {
            DungeonDefinition? dungeon = DungeonCatalog.Find(run.DungeonId);

            if (dungeon is null)
                return new(ErrorCode.DungeonNotFound, null, null);

            var formationResult = await CharacterService.ReadFormationAsync(db, account, cancellationToken);

            if (formationResult.ErrorCode != ErrorCode.None)
                return new(formationResult.ErrorCode, null, null);

            var formation = formationResult.Formation ?? throw new InvalidDataException("성공한 편성 조회에 정보가 없습니다.");
            return new(ErrorCode.None, new DungeonCombat(run, formation, dungeon, _timeProvider, skillState), null);
        }

        // 입장 차감이 커밋된 판에는 지갑이 존재해야 한다. 없으면 정산을 중단한다.
        PlayerWallet wallet = await db.PlayerWallets
            .FromSqlInterpolated($"SELECT * FROM player_wallets WHERE account_id = {accountId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken) ?? throw new InvalidDataException("던전 입장 시 차감한 지갑이 없습니다.");
        WalletRecharge.Apply(wallet, _timeProvider.GetUtcNow());

        if (!DungeonRules.Finish(wallet, run, connectionId, reason.Value))
            throw new InvalidDataException("잠근 던전의 진행 상태와 연결을 확인해야 합니다.");

        DungeonSettlement settlement = DungeonSettlement.FromRun(run);

        if (run.Status == DungeonRunStatus.Cleared && run.EquipmentDefinitionId.HasValue)
        {
            EquipmentDefinition definition = EquipmentCatalog.Find(run.EquipmentDefinitionId.Value)
                ?? throw new InvalidDataException("입장 당시 장비 보상 정보를 찾을 수 없습니다.");
            var equipment = new PlayerEquipment
            {
                AccountId = accountId,
                EquipmentId = Guid.CreateVersion7(),
                DefinitionId = definition.Id,
                Slot = definition.Slot,
                SourceRunId = run.RunId
            };
            // 계정 잠금 안에서 재화·장비·클리어 상태를 한 번에 저장한다.
            db.PlayerEquipment.Add(equipment);
            settlement = settlement with { EquipmentDefinitionId = equipment.DefinitionId, EquipmentId = equipment.EquipmentId };
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(ErrorCode.None, null, settlement);
    }

    // 재조회는 실제 지급된 개별 장비를 반환한다. 예정 보상만 보고 새로 생성하지 않는다.
    private static async Task<DungeonSettlement> ReadSettlementAsync(GameDbContext db, DungeonRun run, CancellationToken cancellationToken)
    {
        DungeonSettlement settlement = DungeonSettlement.FromRun(run);

        if (run.Status != DungeonRunStatus.Cleared || !run.EquipmentDefinitionId.HasValue)
            return settlement;

        var equipment = await db.PlayerEquipment.AsNoTracking()
            .Where(x => x.AccountId == run.AccountId && x.SourceRunId == run.RunId)
            .Select(x => new { x.EquipmentId, x.DefinitionId })
            .SingleOrDefaultAsync(cancellationToken);

        if (equipment is null || equipment.DefinitionId != run.EquipmentDefinitionId.Value)
            throw new InvalidDataException("클리어 기록과 지급된 장비가 일치하지 않습니다.");

        return settlement with { EquipmentDefinitionId = equipment.DefinitionId, EquipmentId = equipment.EquipmentId };
    }

    // 호출자가 계정 행을 잠근 트랜잭션 안에서 다른 게임 작업의 허용 여부를 확인한다.
    internal static Task<bool> HasActiveRunAsync(GameDbContext db, Guid accountId, CancellationToken cancellationToken)
        => db.DungeonRuns.AnyAsync(x => x.AccountId == accountId && x.Status == DungeonRunStatus.InProgress, cancellationToken);

    // 현재 상태와 입장 당시 금액을 반환한다. GoldOnClear와 ElifOnClear는 예정 보상이다.
    private static DungeonAdmissionResult Success(DungeonRun run) => new(ErrorCode.None,
        new DungeonAdmission(run.RunId, run.DungeonId, run.Status, run.StarCandyPaid, run.TicketsPaid, run.GoldOnClear, run.ElifOnClear) { EquipmentDefinitionId = run.EquipmentDefinitionId });
}
