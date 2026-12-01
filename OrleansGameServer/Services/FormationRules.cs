namespace OrleansGameServer.Services;

internal static class FormationRules
{
    internal static long CalculateStat(long mainValue, long sub1Value, long sub2Value)
    {
        if (mainValue < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(mainValue), "능력치는 음수일 수 없습니다.");
        }

        if (sub1Value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sub1Value), "능력치는 음수일 수 없습니다.");
        }

        if (sub2Value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sub2Value), "능력치는 음수일 수 없습니다.");
        }

        //소수점 버리기
        return checked(mainValue + (sub1Value + sub2Value) / 10);
    }
}