using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

internal sealed record StageProgressSnapshot(int HighestClearedStageId, DateTimeOffset NextBattleAtUtc)
{
    internal int FieldHuntHighestClearedStageId { get; init; }
}
internal sealed record StageProgressResult(ErrorCode ErrorCode, StageProgressSnapshot? Progress);
internal sealed record StageBattleSnapshot(Guid OperationId, int StageId, int MonsterId, BattleOutcome Outcome, int Rounds, long PlayerHp, long EnemyHp, bool IsFirstClear, long GoldGranted, long ElifGranted, int HighestClearedStageId, DateTimeOffset CreatedAtUtc, DateTimeOffset NextBattleAtUtc);
internal sealed record StageBattleAttemptResult(ErrorCode ErrorCode, StageBattleSnapshot? Battle);

public sealed class StageService
{
    private readonly IDbContextFactory<GameDbContext> _dbContextFactory;
    private readonly TimeProvider _timeProvider;

    public StageService(IDbContextFactory<GameDbContext> dbContextFactory, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _dbContextFactory = dbContextFactory;
        _timeProvider = timeProvider;
    }

    // 실제 계정에만 초기 진행도를 만들고 저장된 상태를 반환한다.
    internal async Task<StageProgressResult> GetProgressAsync(Guid accountId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        Account? account = await LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new StageProgressResult(ErrorCode.NotAuthenticated, null);

        PlayerStageProgress progress = await GetOrCreateProgressAsync(db, accountId, cancellationToken);
        int fieldHighest = await FieldHuntRewardService.ReadHighestClearedStageIdAsync(db, accountId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var snapshot = new StageProgressSnapshot(progress.HighestClearedStageId, progress.NextBattleAtUtc) { FieldHuntHighestClearedStageId = fieldHighest };
        return new StageProgressResult(ErrorCode.None, snapshot);
    }

    // 서버 편성으로 전투를 계산하고 진행도·재화·결과 기록을 한 번에 확정한다.
    // accountId는 TCP 연결에서 인증한 계정으로 전달해야 한다.
    internal async Task<StageBattleAttemptResult> BattleAsync(Guid accountId, Guid operationId, int stageId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (operationId == Guid.Empty || stageId <= 0)
            return new StageBattleAttemptResult(ErrorCode.InvalidStageRequest, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        Account? account = await LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new StageBattleAttemptResult(ErrorCode.NotAuthenticated, null);

        // 당시 결과를 먼저 확인한다. 보상표나 현재 편성이 바뀌어도 재시도 결과는 같다.
        StageBattle? previous = await db.StageBattles.AsNoTracking()
            .SingleOrDefaultAsync(x => x.AccountId == accountId && x.OperationId == operationId, cancellationToken);

        if (previous is not null)
        {
            if (previous.StageId != stageId)
                return new StageBattleAttemptResult(ErrorCode.StageBattleRequestConflict, null);

            return new StageBattleAttemptResult(ErrorCode.None, CreateSnapshot(previous));
        }

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return new StageBattleAttemptResult(ErrorCode.DungeonAlreadyInProgress, null);

        StageDefinition? stage = StageCatalog.Find(stageId);

        if (stage is null)
            return new StageBattleAttemptResult(ErrorCode.StageNotFound, null);

        PlayerStageProgress progress = await GetOrCreateProgressAsync(db, accountId, cancellationToken);

        if (stageId > (long)progress.HighestClearedStageId + 1)
            return new StageBattleAttemptResult(ErrorCode.StageLocked, null);

        // 같은 DbContext를 사용하므로 별도 트랜잭션에서 자기 잠금을 기다리지 않는다.
        PlayerFormationResult formationResult = await CharacterService.ReadFormationAsync(db, account, cancellationToken);

        if (formationResult.ErrorCode != ErrorCode.None)
            return new StageBattleAttemptResult(formationResult.ErrorCode, null);

        PlayerFormationSnapshot formation = formationResult.Formation ?? throw new InvalidDataException("성공한 편성 조회에 정보가 없습니다.");
        PlayerWallet wallet = await LockWalletAsync(db, accountId, cancellationToken);

        // PostgreSQL 저장 정밀도에 맞춰 최초 응답과 재조회 응답의 시각을 일치시킨다.
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        nowUtc = nowUtc.AddTicks(-(nowUtc.Ticks % TimeSpan.TicksPerMicrosecond));

        if (nowUtc < progress.NextBattleAtUtc)
            return new StageBattleAttemptResult(ErrorCode.StageBattleCooldown, null);

        MonsterDefinition monster = MonsterCatalog.Find(stage.BossMonsterId) ?? throw new InvalidDataException("스테이지 보스 몬스터가 없습니다.");

        cancellationToken.ThrowIfCancellationRequested();
        BattleResult battle = BattleService.SimulateFormation(formation, monster);
        StageReward reward = StageRules.CalculateReward(stage, progress.HighestClearedStageId, battle.Outcome);

        wallet.Gold = checked(wallet.Gold + reward.GoldGranted);
        wallet.Elif = checked(wallet.Elif + reward.ElifGranted);
        progress.HighestClearedStageId = reward.HighestClearedStageId;
        progress.NextBattleAtUtc = nowUtc + StageRules.BattleInterval;

        var history = new StageBattle
        {
            AccountId = accountId,
            OperationId = operationId,
            StageId = stage.Id,
            MonsterId = monster.Id,
            Outcome = battle.Outcome,
            Rounds = battle.Rounds,
            PlayerHp = battle.PlayerHp,
            EnemyHp = battle.EnemyHp,
            IsFirstClear = reward.IsFirstClear,
            GoldGranted = reward.GoldGranted,
            ElifGranted = reward.ElifGranted,
            HighestClearedStageId = reward.HighestClearedStageId,
            CreatedAtUtc = nowUtc,
            NextBattleAtUtc = progress.NextBattleAtUtc
        };
        db.StageBattles.Add(history);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new StageBattleAttemptResult(ErrorCode.None, CreateSnapshot(history));
    }

    // 같은 계정의 전투·편성 변경을 직렬화하면서 지갑 INSERT의 외래 키 검사는 허용한다.
    internal static Task<Account?> LockAccountAsync(GameDbContext db, Guid accountId, CancellationToken cancellationToken)
        => db.Accounts.FromSqlInterpolated($"SELECT * FROM accounts WHERE id = {accountId} FOR NO KEY UPDATE").SingleOrDefaultAsync(cancellationToken);

    // 호출자가 계정을 잠근 상태에서만 생성한다. 저장은 바깥 트랜잭션에서 담당한다.
    private static async Task<PlayerStageProgress> GetOrCreateProgressAsync(GameDbContext db, Guid accountId, CancellationToken cancellationToken)
    {
        PlayerStageProgress? progress = await db.PlayerStageProgresses.SingleOrDefaultAsync(x => x.AccountId == accountId, cancellationToken);

        if (progress is null)
        {
            progress = new PlayerStageProgress { AccountId = accountId };
            db.PlayerStageProgresses.Add(progress);
        }

        if (progress.HighestClearedStageId < 0 || progress.HighestClearedStageId > StageCatalog.Count)
            throw new InvalidDataException("저장된 진행도에 해당하는 스테이지가 없습니다.");

        return progress;
    }

    // 지갑이 없으면 기존 초기 지급량으로 생성한다. 다른 경로에서 먼저 만들었으면 그대로 사용한다.
    internal static async Task<PlayerWallet> LockWalletAsync(GameDbContext db, Guid accountId, CancellationToken cancellationToken)
    {
        var query = db.PlayerWallets.FromSqlInterpolated($"SELECT * FROM player_wallets WHERE account_id = {accountId} FOR UPDATE");
        PlayerWallet? wallet = await query.SingleOrDefaultAsync(cancellationToken);

        if (wallet is not null)
            return wallet;

        var initial = new PlayerWallet { AccountId = accountId };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO player_wallets (account_id, gold, elif, star_candy, dungeon_ticket)
            VALUES ({accountId}, {initial.Gold}, {initial.Elif}, {initial.StarCandy}, {initial.DungeonTicket})
            ON CONFLICT (account_id) DO NOTHING
            """, cancellationToken);
        return await query.SingleAsync(cancellationToken);
    }

    // 변경 가능한 EF 엔터티 대신 저장 당시 값만 가진 결과를 반환한다.
    private static StageBattleSnapshot CreateSnapshot(StageBattle battle)
        => new(battle.OperationId, battle.StageId, battle.MonsterId, battle.Outcome, battle.Rounds, battle.PlayerHp, battle.EnemyHp, battle.IsFirstClear, battle.GoldGranted, battle.ElifGranted, battle.HighestClearedStageId, battle.CreatedAtUtc, battle.NextBattleAtUtc);
}
