namespace OrleansGameServer.Data;

// 기존 단일 전투와 별도로 1챕터 필드 사냥의 최고 클리어 번호를 저장한다.
internal sealed class FieldHuntProgress
{
    public Guid AccountId { get; set; }
    public int HighestClearedStageId { get; set; }
}

// 같은 판을 재조회하면 당시 화면과 실제 지급액을 그대로 돌려준다.
internal sealed class FieldHuntClearReceipt
{
    public Guid AccountId { get; set; }
    public Guid HuntId { get; set; }
    public int AttemptNumber { get; set; }
    public int StageId { get; set; }
    public required string StageName { get; set; }
    public long PlayerHp { get; set; }
    public long PlayerMaxHp { get; set; }
    public int PlayerPositionMm { get; set; }
    public bool IsFirstClear { get; set; }
    public long GoldGranted { get; set; }
    public long ElifGranted { get; set; }
    public int HighestClearedStageId { get; set; }
}
