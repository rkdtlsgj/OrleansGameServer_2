namespace OrleansGameServer.Data;

internal enum CharacterAcquisitionType
{
    Draw = 1,
    Exchange = 2
}

// 성공한 뽑기 또는 교환 한 건의 당시 결과를 보관한다.
internal class CharacterAcquisition
{
    public Guid AccountId { get; set; }

    // 재시도시 찾는 ID
    public Guid OperationId { get; set; }

    public CharacterAcquisitionType AcquisitionType { get; set; }
    public int CharacterId { get; set; }
    public bool IsNew { get; set; }

    public long ShardsGranted { get; set; }
    public long ElifSpent { get; set; }
    public long DrawPointsGranted { get; set; }
    public long DrawPointsSpent { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
}