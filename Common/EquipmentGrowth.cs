namespace OrleansGameServer.Common.Protocol;

// Unity의 확인 창과 서버 정산에서 같은 비용표를 사용한다.
public static class EquipmentGrowth
{
    public const int MaxLevel = 10;
    public const int MaxBatchSize = 50;
    public const int StoneCost = 1;
    public const int AttackPerLevel = 1;
    public const int HpPerLevel = 5;
    public const int DefensePerLevel = 1;

    public static long GoldCost(int currentLevel)
    {
        if (currentLevel is < 0 or >= MaxLevel)
            throw new ArgumentOutOfRangeException(nameof(currentLevel));

        return (currentLevel + 1) * 5L;
    }

    public static long DismantleYield(int definitionId) => definitionId switch
    {
        3001 or 3002 => 1,
        3003 or 3004 => 3,
        _ => 0
    };

    public static long SalePrice(int definitionId) => DismantleYield(definitionId) * 5;
}
