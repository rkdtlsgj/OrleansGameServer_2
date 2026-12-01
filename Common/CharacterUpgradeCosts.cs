namespace OrleansGameServer.Common;

// 서버와 Unity가 같은 기준으로 현재 등급에서 다음 등급까지의 비용을 조회한다.
public static class CharacterUpgradeCosts
{
    public const int MaxStar = 5;

    public static (long ShardCost, long GoldCost) ForCurrentStar(int currentStar) => currentStar switch
    {
        1 => (10L, 10L),
        2 => (20L, 20L),
        3 => (40L, 30L),
        4 => (80L, 40L),
        _ => throw new ArgumentOutOfRangeException(nameof(currentStar), "다음 등급의 승급 비용이 없습니다.")
    };
}
