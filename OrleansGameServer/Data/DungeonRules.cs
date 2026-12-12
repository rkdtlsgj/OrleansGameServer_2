using OrleansGameServer.Data;

namespace OrleansGameServer.Services;

internal enum DungeonEntryStatus { Entered, AlreadyInDungeon, NotEnoughStarCandy, NotEnoughDungeonTicket }
internal enum DungeonEndReason { Victory, Defeat, Disconnected }

// 서비스는 같은 트랜잭션에서 계정·지갑을 잠그고 자동 충전을 반영한 뒤 이 규칙을 호출한다.
internal static class DungeonRules
{
    // current는 같은 계정에서 조회한 입장 기록이다. 부족한 재화는 일부만 차감하지 않는다.
    internal static DungeonEntryStatus Enter(PlayerWallet wallet, DungeonDefinition dungeon, Guid runId,
        Guid connectionId, DungeonRun? current, out DungeonRun? entered)
    {
        entered = null;
        ValidateWallet(wallet);
        ArgumentNullException.ThrowIfNull(dungeon);
        dungeon.Validate();

        if (runId == Guid.Empty)
            throw new ArgumentException("입장 ID가 필요합니다.", nameof(runId));

        if (connectionId == Guid.Empty)
            throw new ArgumentException("연결 ID가 필요합니다.", nameof(connectionId));

        if (current != null)
        {
            if (current.AccountId != wallet.AccountId)
                throw new InvalidOperationException("다른 계정의 던전 기록입니다.");

            if (current.Status == DungeonRunStatus.InProgress)
                return DungeonEntryStatus.AlreadyInDungeon;

            if (current.Status is not (DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled) || current.RunId == runId)
                throw new InvalidOperationException("입장 기록의 상태나 새 입장 ID를 확인해야 합니다.");
        }

        if (wallet.StarCandy < dungeon.StarCandyCost)
            return DungeonEntryStatus.NotEnoughStarCandy;

        if (wallet.DungeonTicket < dungeon.TicketCost)
            return DungeonEntryStatus.NotEnoughDungeonTicket;

        entered = new DungeonRun
        {
            AccountId = wallet.AccountId,
            RunId = runId,
            ConnectionId = connectionId,
            DungeonId = dungeon.Id,
            StarCandyPaid = dungeon.StarCandyCost,
            TicketsPaid = dungeon.TicketCost,
            GoldOnClear = dungeon.GoldReward,
            ElifOnClear = dungeon.ElifReward,
            EquipmentDefinitionId = dungeon.EquipmentDefinitionId
        };
        wallet.StarCandy -= entered.StarCandyPaid;
        wallet.DungeonTicket -= entered.TicketsPaid;
        return DungeonEntryStatus.Entered;
    }

    // 승리 판정과 종료된 연결의 ID는 서버가 결정한다. 이미 끝난 기록은 다시 정산하지 않는다.
    internal static bool Finish(PlayerWallet wallet, DungeonRun run, Guid connectionId, DungeonEndReason reason)
    {
        ValidateWallet(wallet);
        ArgumentNullException.ThrowIfNull(run);

        if (connectionId == Guid.Empty)
            throw new ArgumentException("연결 ID가 필요합니다.", nameof(connectionId));

        if (reason is not (DungeonEndReason.Victory or DungeonEndReason.Defeat or DungeonEndReason.Disconnected))
            throw new ArgumentOutOfRangeException(nameof(reason));

        if (run.AccountId == Guid.Empty || run.RunId == Guid.Empty || run.ConnectionId == Guid.Empty || run.DungeonId <= 0)
            throw new InvalidDataException("던전 입장 기록의 식별자가 잘못되었습니다.");

        if (run.AccountId != wallet.AccountId || run.ConnectionId != connectionId)
            return false;

        if (run.Status is DungeonRunStatus.Cleared or DungeonRunStatus.Refunded or DungeonRunStatus.Canceled)
            return false;

        if (run.Status != DungeonRunStatus.InProgress)
            throw new InvalidDataException("잘못된 던전 진행 상태입니다.");

        if (run.StarCandyPaid < 0 || run.TicketsPaid < 0 || run.GoldOnClear < 0 || run.ElifOnClear < 0)
            throw new InvalidDataException("던전 입장 기록에 음수 재화가 있습니다.");

        // 모든 합계가 범위 안에 있을 때만 잔액과 상태를 바꾼다.
        if (reason == DungeonEndReason.Victory)
        {
            long gold = checked(wallet.Gold + run.GoldOnClear);
            long elif = checked(wallet.Elif + run.ElifOnClear);
            wallet.Gold = gold;
            wallet.Elif = elif;
            run.Status = DungeonRunStatus.Cleared;
        }
        else
        {
            // 환불은 입장 시 지불한 전액을 반환한다. 자동 충전 상한을 적용하지 않는다.
            long starCandy = checked(wallet.StarCandy + run.StarCandyPaid);
            long tickets = checked(wallet.DungeonTicket + run.TicketsPaid);
            wallet.StarCandy = starCandy;
            wallet.DungeonTicket = tickets;
            run.Status = DungeonRunStatus.Refunded;
        }

        return true;
    }

    private static void ValidateWallet(PlayerWallet wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);

        if (wallet.AccountId == Guid.Empty)
            throw new ArgumentException("지갑의 계정 ID가 필요합니다.", nameof(wallet));

        if (wallet.StarCandy < 0 || wallet.DungeonTicket < 0 || wallet.Gold < 0 || wallet.Elif < 0)
            throw new InvalidDataException("지갑에 음수 재화가 있습니다.");
    }
}
