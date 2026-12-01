namespace OrleansGameServer.Services;

public enum YachtCategory { Aces, Deuces, Threes, Fours, Fives, Sixes, Choice, FourOfAKind, FullHouse, SmallStraight, LargeStraight, Yacht }

internal static class YachtRules
{
    internal const int DiceCount = 5;
    internal const int CategoryCount = 12;
    internal const int MaxRolls = 3;

    // 주사위 순서를 바꾸지 않고 선택한 한 칸의 점수를 계산한다.
    internal static int CalculateScore(YachtCategory category, ReadOnlySpan<int> dice)
    {
        if ((int)category is < 0 or >= CategoryCount)
            throw new ArgumentOutOfRangeException(nameof(category), "등록되지 않은 야추 점수 항목입니다.");

        if (dice.Length != DiceCount)
            throw new ArgumentException("주사위는 정확히 5개여야 합니다.", nameof(dice));

        Span<int> counts = stackalloc int[7];
        counts.Clear();
        int sum = 0;

        foreach (int die in dice)
        {
            if (die is < 1 or > 6)
                throw new ArgumentOutOfRangeException(nameof(dice), "주사위 눈은 1부터 6까지입니다.");

            counts[die]++;
            sum += die;
        }

        if (category <= YachtCategory.Sixes)
            return counts[(int)category + 1] * ((int)category + 1);

        int maximumCount = 0, currentStraight = 0, longestStraight = 0;
        bool hasPair = false, hasTriple = false;

        for (int face = 1; face <= 6; face++)
        {
            maximumCount = Math.Max(maximumCount, counts[face]);
            hasPair |= counts[face] == 2;
            hasTriple |= counts[face] == 3;
            currentStraight = counts[face] > 0 ? currentStraight + 1 : 0;
            longestStraight = Math.Max(longestStraight, currentStraight);
        }

        return category switch
        {
            YachtCategory.Choice => sum,
            YachtCategory.FourOfAKind => maximumCount >= 4 ? sum : 0,
            YachtCategory.FullHouse => hasPair && hasTriple ? sum : 0,
            YachtCategory.SmallStraight => longestStraight >= 4 ? 15 : 0,
            YachtCategory.LargeStraight => longestStraight == 5 ? 30 : 0,
            YachtCategory.Yacht when counts[1] == DiceCount => 70,
            YachtCategory.Yacht => maximumCount == DiceCount ? 50 : 0,
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };
    }

    // 미기입 칸은 0점으로 보고, 상단 합계가 55점 이상이면 보너스 40점을 한 번 더한다.
    internal static int CalculateTotal(ReadOnlySpan<int?> scores)
    {
        if (scores.Length != CategoryCount)
            throw new ArgumentException("점수표는 정확히 12칸이어야 합니다.", nameof(scores));

        ReadOnlySpan<int> maximumScores = [5, 10, 15, 20, 25, 30, 30, 30, 28, 15, 30, 70];
        int total = 0, upperTotal = 0;

        for (int category = 0; category < scores.Length; category++)
        {
            int score = scores[category] ?? 0;

            if (score < 0 || score > maximumScores[category])
                throw new ArgumentOutOfRangeException(nameof(scores), "점수 항목의 허용 범위를 벗어났습니다.");

            total += score;

            if (category <= (int)YachtCategory.Sixes)
                upperTotal += score;
        }

        return total + (upperTotal >= 55 ? 40 : 0);
    }
}
