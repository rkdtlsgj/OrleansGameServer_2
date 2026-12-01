using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

internal interface IFieldHuntRewardStore
{
    Task<int> GetHighestClearedStageIdAsync(Guid accountId, CancellationToken cancellationToken);
    Task<FieldHuntClearReceipt?> FindReceiptAsync(Guid accountId, Guid huntId, int? attemptNumber, CancellationToken cancellationToken);
    Task<(ErrorCode ErrorCode, FieldHuntClearReceipt? Receipt)> SettleAsync(Guid accountId, PlayerFieldHuntSnapshot victory, CancellationToken cancellationToken);
}

public sealed class FieldHuntRewardService(IDbContextFactory<GameDbContext> dbContextFactory) : IFieldHuntRewardStore
{
    private readonly IDbContextFactory<GameDbContext> _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));

    async Task<int> IFieldHuntRewardStore.GetHighestClearedStageIdAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ReadHighestClearedStageIdAsync(db, accountId, cancellationToken);
    }

    // 첫 클리어 전에는 행을 만들지 않고 0을 반환한다.
    internal static Task<int> ReadHighestClearedStageIdAsync(GameDbContext db, Guid accountId, CancellationToken cancellationToken)
        => db.FieldHuntProgresses.Where(x => x.AccountId == accountId)
            .Select(x => x.HighestClearedStageId).SingleOrDefaultAsync(cancellationToken);

    async Task<FieldHuntClearReceipt?> IFieldHuntRewardStore.FindReceiptAsync(Guid accountId, Guid huntId, int? attemptNumber, CancellationToken cancellationToken)
    {
        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await FindReceiptAsync(db, accountId, huntId, attemptNumber, cancellationToken);
    }

    // 실제 전투가 만든 클리어 상태만 받고, 인증된 계정의 같은 판에는 한 번만 지급한다.
    async Task<(ErrorCode ErrorCode, FieldHuntClearReceipt? Receipt)> IFieldHuntRewardStore.SettleAsync(
        Guid accountId, PlayerFieldHuntSnapshot victory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(victory);

        if (victory.Status != FieldHuntStatus.Cleared || victory.HuntId == Guid.Empty || victory.AttemptNumber < 1 || victory.StageId < 1 ||
            victory.PlayerHp <= 0 || victory.PlayerHp > victory.PlayerMaxHp || victory.PlayerPositionMm < 0 || victory.RemainingFieldMonsters != 0 ||
            victory.BossActive || victory.TargetSlot.HasValue || victory.MonsterId.HasValue || victory.TargetHp != 0)
            return (ErrorCode.InvalidStageRequest, null);

        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Account? account = await StageService.LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return (ErrorCode.NotAuthenticated, null);

        FieldHuntClearReceipt? previous = await FindReceiptAsync(db, accountId, victory.HuntId, victory.AttemptNumber, cancellationToken);

        if (previous is not null)
        {
            if (previous.StageId != victory.StageId)
                return (ErrorCode.StageBattleRequestConflict, null);

            return (ErrorCode.None, previous);
        }

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return (ErrorCode.DungeonAlreadyInProgress, null);

        FieldHuntStage? stage = FieldHuntCatalog.Find(victory.StageId);

        if (stage is null)
            return (ErrorCode.StageNotFound, null);

        FieldHuntProgress? progress = await db.FieldHuntProgresses.SingleOrDefaultAsync(x => x.AccountId == accountId, cancellationToken);
        int highest = progress?.HighestClearedStageId ?? 0;

        if (stage.Id > highest + 1)
            return (ErrorCode.StageLocked, null);

        if (progress is null)
        {
            progress = new FieldHuntProgress { AccountId = accountId };
            db.FieldHuntProgresses.Add(progress);
        }

        bool firstClear = stage.Id > highest;
        progress.HighestClearedStageId = Math.Max(highest, stage.Id);
        var receipt = new FieldHuntClearReceipt
        {
            AccountId = accountId, HuntId = victory.HuntId, AttemptNumber = victory.AttemptNumber,
            StageId = stage.Id, StageName = stage.Name, IsFirstClear = firstClear,
            PlayerHp = victory.PlayerHp, PlayerMaxHp = victory.PlayerMaxHp, PlayerPositionMm = victory.PlayerPositionMm,
            GoldGranted = stage.GoldReward, ElifGranted = firstClear ? stage.FirstClearElifReward : 0,
            HighestClearedStageId = progress.HighestClearedStageId
        };

        PlayerWallet wallet = await StageService.LockWalletAsync(db, accountId, cancellationToken);
        wallet.Gold = checked(wallet.Gold + receipt.GoldGranted);
        wallet.Elif = checked(wallet.Elif + receipt.ElifGranted);
        db.FieldHuntClearReceipts.Add(receipt);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (ErrorCode.None, receipt);
    }

    private static Task<FieldHuntClearReceipt?> FindReceiptAsync(GameDbContext db, Guid accountId, Guid huntId, int? attemptNumber, CancellationToken cancellationToken)
    {
        var huntReceipts = db.FieldHuntClearReceipts.AsNoTracking().Where(x => x.AccountId == accountId && x.HuntId == huntId);

        if (attemptNumber is int number)
            return huntReceipts.SingleOrDefaultAsync(x => x.AttemptNumber == number, cancellationToken);

        // 첫 판이 패배했어도 이후 판의 승리 기록이 있으면 같은 사냥 ID를 다시 열 수 없다.
        return huntReceipts.OrderByDescending(x => x.AttemptNumber).FirstOrDefaultAsync(cancellationToken);
    }
}
