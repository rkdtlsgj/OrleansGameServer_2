using Microsoft.EntityFrameworkCore;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Data;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Services;

public sealed partial class EquipmentService
{
    public async Task<PlayerEquipmentActionResult> ProcessAsync(Guid accountId, Guid operationId, EquipmentAction action,
        Guid[] equipmentIds, int[] expectedLevels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (operationId == Guid.Empty || !Enum.IsDefined(action) || equipmentIds is not { Length: >= 1 and <= EquipmentGrowth.MaxBatchSize }
            || expectedLevels is null || equipmentIds.Length != expectedLevels.Length || (action == EquipmentAction.Enhance && equipmentIds.Length != 1))
            return new(ErrorCode.InvalidEquipmentRequest, null);

        if (equipmentIds.Contains(Guid.Empty) || equipmentIds.Distinct().Count() != equipmentIds.Length
            || expectedLevels.Any(level => level is < 0 or > EquipmentGrowth.MaxLevel))
            return new(ErrorCode.InvalidEquipmentRequest, null);

        // 선택 순서가 바뀌어도 같은 장비와 같은 단계의 요청이면 이전 영수증을 반환한다.
        Guid[] ids = equipmentIds.ToArray();
        int[] levels = expectedLevels.ToArray();
        Array.Sort(ids, levels);
        await using GameDbContext db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        Account? account = await StageService.LockAccountAsync(db, accountId, cancellationToken);

        if (account is null)
            return new(ErrorCode.NotAuthenticated, null);

        EquipmentOperation? previous = await db.EquipmentOperations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.AccountId == accountId && x.OperationId == operationId, cancellationToken);

        if (previous != null)
        {
            if (previous.Action != action || !ids.SequenceEqual(previous.EquipmentIds) || !levels.SequenceEqual(previous.ExpectedLevels))
                return new(ErrorCode.EquipmentActionConflict, null);

            return ToResult(previous);
        }

        if (!account.StarterCharactersGranted)
            return new(ErrorCode.CharactersNotInitialized, null);

        if (await DungeonService.HasActiveRunAsync(db, accountId, cancellationToken))
            return new(ErrorCode.DungeonAlreadyInProgress, null);

        var items = await db.PlayerEquipment.Where(x => x.AccountId == accountId && !x.IsDisposed && ids.Contains(x.EquipmentId))
            .ToDictionaryAsync(x => x.EquipmentId, cancellationToken);

        if (items.Count != ids.Length)
            return new(ErrorCode.EquipmentNotOwned, null);

        var receipt = new EquipmentOperation
        {
            AccountId = accountId, OperationId = operationId, Action = action,
            EquipmentIds = ids, ExpectedLevels = levels, CreatedAtUtc = DateTimeOffset.UtcNow
        };

        for (int i = 0; i < ids.Length; i++)
        {
            PlayerEquipment item = items[ids[i]];

            if (item.EnhancementLevel != levels[i])
                return new(ErrorCode.EquipmentVersionMismatch, null);

            if (action != EquipmentAction.Enhance && item.EquippedCharacterId.HasValue)
                return new(ErrorCode.EquipmentAlreadyEquipped, null);

            if (EquipmentGrowth.DismantleYield(item.DefinitionId) == 0 || EquipmentCatalog.Find(item.DefinitionId)?.Slot != item.Slot)
                return new(ErrorCode.InvalidEquipmentRequest, null);

            switch (action)
            {
                case EquipmentAction.Dismantle:
                    receipt.StoneDelta += EquipmentGrowth.DismantleYield(item.DefinitionId);
                    break;
                case EquipmentAction.Sell:
                    receipt.GoldDelta += EquipmentGrowth.SalePrice(item.DefinitionId);
                    break;
                case EquipmentAction.Enhance:
                    if (item.EnhancementLevel == EquipmentGrowth.MaxLevel)
                        return new(ErrorCode.EquipmentMaxLevel, null);

                    receipt.GoldDelta = -EquipmentGrowth.GoldCost(item.EnhancementLevel);
                    receipt.StoneDelta = -EquipmentGrowth.StoneCost;
                    receipt.NewLevel = item.EnhancementLevel + 1;
                    break;
            }
        }

        PlayerWallet? wallet = await PlayerService.LockOrCreateWalletAsync(db, accountId, cancellationToken);

        if (wallet is null)
            return new(ErrorCode.NotAuthenticated, null);

        if (wallet.Gold < -receipt.GoldDelta)
            return new(ErrorCode.NotEnoughGold, null);

        if (wallet.EnhancementStones < -receipt.StoneDelta)
            return new(ErrorCode.NotEnoughEnhancementStones, null);

        wallet.Gold = checked(wallet.Gold + receipt.GoldDelta);
        wallet.EnhancementStones = checked(wallet.EnhancementStones + receipt.StoneDelta);

        if (receipt.NewLevel is int next)
        {
            PlayerEquipment item = items[ids[0]];
            item.EnhancementLevel = next;
            _ = CreateSnapshot(item);
        }
        else
        {
            foreach (PlayerEquipment item in items.Values)
                item.IsDisposed = true;
        }

        db.EquipmentOperations.Add(receipt);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToResult(receipt);
    }

    private static PlayerEquipmentActionResult ToResult(EquipmentOperation receipt) => new(ErrorCode.None,
        new(receipt.OperationId, receipt.Action, receipt.EquipmentIds.Length, receipt.GoldDelta, receipt.StoneDelta, receipt.NewLevel));
}
