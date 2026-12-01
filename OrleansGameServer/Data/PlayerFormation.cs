namespace OrleansGameServer.Data;

internal class PlayerFormation
{
    public Guid AccountId { get; set; }

    public int MainCharacterId { get; set; }
    public int? SubCharacter1Id { get; set; }
    public int? SubCharacter2Id { get; set; }

    public long Version { get; set; }
}