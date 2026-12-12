namespace OrleansGameServer.Data;

internal class PlayerCharacter
{
    public Guid AccountId { get; set; }
    public int CharacterId { get; set; }

    public int Level { get; set; } = 1;

    public int CurrentStar { get; set; }

    public long ShardCount { get; set; }

    public long EquipmentVersion { get; set; }
}
