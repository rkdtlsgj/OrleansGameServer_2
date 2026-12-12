namespace OrleansGameServer.Data;

internal class PlayerWallet
{
    public Guid AccountId { get; set; }

    public long Gold { get; set; }
    public long Elif { get; set; }
    public long DrawPoints { get; set; }
    public long EnhancementStones { get; set; }
    public long StarCandy { get; set; } = 20;
    public long DungeonTicket { get; set; } = 3;
    public DateTimeOffset StarCandyRechargeBaseUtc { get; set; }
    public DateTimeOffset DungeonTicketResetAtUtc { get; set; }
}
