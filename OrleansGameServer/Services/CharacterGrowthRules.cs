namespace OrleansGameServer.Services;

internal static class CharacterGrowthRules
{
    internal static long CalculateStat(int baseValue, int baseStar, int currentStar)
    {
        if (baseValue < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(baseValue), "기본 능력치 오류");
        }

        if (baseStar < 1 || baseStar > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(baseStar), "태생 등급 오류");
        }

        if (currentStar < baseStar || currentStar > Common.CharacterUpgradeCosts.MaxStar)
        {
            throw new ArgumentOutOfRangeException(nameof(currentStar), "등급 오류");
        }

        int upgradeCount = currentStar - baseStar;

        // 승급 보너스는 태생 능력치를 기준으로 누적한다.
        int bonusPercent = upgradeCount * 35;

        return (long)baseValue * (100 + bonusPercent) / 100;
    }
}
