using OrleansGameServer.Data;

namespace OrleansGameServer.Services;

internal static class WalletRecharge
{
    private const long StarCandyLimit = 200;

    private static readonly TimeSpan StarCandyInterval = TimeSpan.FromMinutes(10);

    private const long DungeonTicketRefillAmount = 3;

    private static readonly TimeSpan KoreaOffset = TimeSpan.FromHours(9);

    // 반환값: 충전 후 보유량
    internal static long CalculateStarCandy(long currentAmount, DateTimeOffset rechargeBaseUtc, DateTimeOffset nowUtc, out DateTimeOffset updatedRechargeBaseUtc)
    {
        if (currentAmount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentAmount));
        }

        updatedRechargeBaseUtc = rechargeBaseUtc;

        // 서버 시각이 뒤로 조정되어도 기준 시각을 되돌리지 않는다.
        if (nowUtc <= rechargeBaseUtc)
        {
            return currentAmount;
        }

        // 초과 보유량은 보존하되, 가득 찬 동안의 시간은 적립하지 않는다.
        if (currentAmount >= StarCandyLimit)
        {
            updatedRechargeBaseUtc = nowUtc;
            return currentAmount;
        }

        TimeSpan elapsed = nowUtc - rechargeBaseUtc;

        long rechargeCount = elapsed.Ticks / StarCandyInterval.Ticks;

        long availableSpace = StarCandyLimit - currentAmount;

        rechargeCount = Math.Min(rechargeCount, availableSpace);

        long updatedAmount = currentAmount + rechargeCount;

        if (updatedAmount == StarCandyLimit)
        {
            // 상한에 도달했다면 남은 충전 대기 시간도 버린다.
            updatedRechargeBaseUtc = nowUtc;
        }
        else
        {
            // 지급한 시간만 소비한다.
            // 25분이 지났다면 20분만 소비하고 5분은 남긴다.
            updatedRechargeBaseUtc = rechargeBaseUtc.AddTicks(rechargeCount * StarCandyInterval.Ticks);
        }

        return updatedAmount;
    }

    // 반환값: 충전 후 입장권 수량
    internal static long CalculateDungeonTicket(long currentAmount, DateTimeOffset lastResetAtUtc, DateTimeOffset nowUtc, out DateTimeOffset updatedResetAtUtc)
    {
        if (currentAmount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentAmount));
        }

        updatedResetAtUtc = lastResetAtUtc;

        // 일단은 한국시간 으로 체크
        DateTime lastResetDate = lastResetAtUtc.ToOffset(KoreaOffset).Date;

        DateTime today = nowUtc.ToOffset(KoreaOffset).Date;

        // 같은 날의 반복 요청과 과거로 조정된 시각은 처리하지 않는다.
        if (today <= lastResetDate)
        {
            return currentAmount;
        }

        // 이미 3개 이상이어도 오늘 처리했다는 시각은 갱신한다.
        updatedResetAtUtc = nowUtc;

        // 기존 수량이 많으면 보존한다. 미접속 일수만큼 누적하지 않는다.
        return Math.Max(currentAmount, DungeonTicketRefillAmount);
    }

    // 지갑 잠금이 끝난 뒤의 같은 시각으로 두 재화의 충전량과 기준 시각을 갱신한다.
    internal static void Apply(PlayerWallet wallet, DateTimeOffset nowUtc)
    {
        long candy = CalculateStarCandy(wallet.StarCandy, wallet.StarCandyRechargeBaseUtc, nowUtc, out DateTimeOffset candyBaseUtc);
        long tickets = CalculateDungeonTicket(wallet.DungeonTicket, wallet.DungeonTicketResetAtUtc, nowUtc, out DateTimeOffset ticketResetUtc);
        wallet.StarCandy = candy;
        wallet.StarCandyRechargeBaseUtc = candyBaseUtc;
        wallet.DungeonTicket = tickets;
        wallet.DungeonTicketResetAtUtc = ticketResetUtc;
    }
}