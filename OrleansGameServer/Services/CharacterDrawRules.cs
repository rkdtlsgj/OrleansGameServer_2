using OrleansGameServer.Common;

namespace OrleansGameServer.Services;

internal static class CharacterDrawRules
{
    internal const long DrawCost = 10;
    internal const long PointsPerDraw = 1;
    internal const long ExchangePointCost = 100;

    // 현재 포인트로 선택 교환할 수 있는 캐릭터인지 확인한다.
    internal static bool IsExchangeCharacter(int characterId)
    {
        return characterId == 1001 || characterId == 1002 || characterId == 1003;
    }

    // 0~99 중 전달받은 숫자를 당첨 캐릭터로 바꾼다.
    internal static int SelectCharacterId(int roll)
    {
        if (roll < 0 || roll >= 100)
            throw new ArgumentOutOfRangeException(nameof(roll), "추첨 오류");

        if (roll < 70)
            return 1001;

        if (roll < 95)
            return 1002;

        return 1003;
    }

    internal static long GetDuplicateShards(int baseStar)
    {
        return baseStar switch
        {
            1 => 1L,
            2 => 5L,
            3 => 20L,
            _ => throw new ArgumentOutOfRangeException(nameof(baseStar), "태생 등급 오류.")
        };
    }

    // JSON 정의가 현재 고정된 뽑기 대상과 일치하는지 확인한다.
    internal static void ValidateDefinition(CharacterDefinition? definition, int characterId)
    {
        int expectedBaseStar = characterId switch
        {
            1001 => 1,
            1002 => 2,
            1003 => 3,
            _ => throw new InvalidDataException($"뽑기 대상 오류: {characterId}")
        };

        if (definition is null || definition.Id != characterId || definition.BaseStar != expectedBaseStar)
            throw new InvalidDataException($"뽑기 대상 정보 오류: {characterId}");
    }
}