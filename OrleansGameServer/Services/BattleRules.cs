namespace OrleansGameServer.Services;

internal static class BattleRules
{
    // 기본 공격의 피해량을 계산한다.
    internal static long CalculateDamage(long attack, long defense)
    {
        if (attack < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(attack), "공격력은 음수일 수 없습니다.");
        }

        if (defense < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(defense), "방어력은 음수일 수 없습니다.");
        }

        // 방어력이 높아도 기본 공격은 최소 1의 피해를 준다.
        return Math.Max(1L, attack - defense);
    }
}