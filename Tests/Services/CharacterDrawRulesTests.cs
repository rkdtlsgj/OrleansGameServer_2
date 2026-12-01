using OrleansGameServer.Common;
using OrleansGameServer.Data;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class CharacterDrawRulesTests
{
    [Fact]
    public void Rules_HaveApprovedCosts()
    {
        Assert.Equal(10L, CharacterDrawRules.DrawCost);
        Assert.Equal(1L, CharacterDrawRules.PointsPerDraw);
        Assert.Equal(100L, CharacterDrawRules.ExchangePointCost);
    }

    [Fact]
    public void Selection_CoversExactIntervals()
    {
        // 무작위 표본 대신 가능한 정수 100개를 모두 확인한다.
        int[] actual = Enumerable.Range(0, 100)
            .Select(CharacterDrawRules.SelectCharacterId)
            .ToArray();
        int[] expected =
        [
            .. Enumerable.Repeat(1001, 70),
            .. Enumerable.Repeat(1002, 25),
            .. Enumerable.Repeat(1003, 5)
        ];

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void SelectCharacterId_RejectsOutOfRangeRoll(int roll)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CharacterDrawRules.SelectCharacterId(roll));
    }

    [Theory]
    [InlineData(int.MinValue, false)]
    [InlineData(0, false)]
    [InlineData(1000, false)]
    [InlineData(1001, true)]
    [InlineData(1002, true)]
    [InlineData(1003, true)]
    [InlineData(1004, false)]
    [InlineData(int.MaxValue, false)]
    public void IsExchangeCharacter_AllowsOnlyCurrentPool(int characterId, bool expected)
    {
        Assert.Equal(expected, CharacterDrawRules.IsExchangeCharacter(characterId));
    }

    [Theory]
    [InlineData(1, 1L)]
    [InlineData(2, 5L)]
    [InlineData(3, 20L)]
    public void GetDuplicateShards_UsesBaseStar(int baseStar, long expected)
    {
        Assert.Equal(expected, CharacterDrawRules.GetDuplicateShards(baseStar));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void GetDuplicateShards_RejectsUnsupportedBaseStar(int baseStar)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CharacterDrawRules.GetDuplicateShards(baseStar));
    }

    [Theory]
    [InlineData(1001, 1)]
    [InlineData(1002, 2)]
    [InlineData(1003, 3)]
    public void ValidateDefinition_AcceptsMatchingPoolDefinition(int characterId, int baseStar)
    {
        CharacterDrawRules.ValidateDefinition(CreateDefinition(characterId, baseStar), characterId);
    }

    [Theory]
    [InlineData(1001)]
    [InlineData(1002)]
    [InlineData(1003)]
    public void ValidateDefinition_RejectsMissingDefinition(int characterId)
    {
        Assert.Throws<InvalidDataException>(() =>
            CharacterDrawRules.ValidateDefinition(null, characterId));
    }

    [Theory]
    [InlineData(1001, 1002, 1)]
    [InlineData(1002, 1003, 2)]
    [InlineData(1003, 1001, 3)]
    public void ValidateDefinition_RejectsDifferentId(
        int requestedId, int definitionId, int expectedBaseStar)
    {
        // 태생 성급은 기대값으로 맞춰 ID 비교가 빠지는 오류를 잡는다.
        CharacterDefinition definition = CreateDefinition(definitionId, expectedBaseStar);

        Assert.Throws<InvalidDataException>(() =>
            CharacterDrawRules.ValidateDefinition(definition, requestedId));
    }

    [Theory]
    [InlineData(1001, 2)]
    [InlineData(1002, 3)]
    [InlineData(1003, 1)]
    public void ValidateDefinition_RejectsDifferentBaseStar(int characterId, int baseStar)
    {
        Assert.Throws<InvalidDataException>(() =>
            CharacterDrawRules.ValidateDefinition(CreateDefinition(characterId, baseStar), characterId));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1004)]
    public void ValidateDefinition_RejectsCharacterOutsidePool(int characterId)
    {
        Assert.Throws<InvalidDataException>(() =>
            CharacterDrawRules.ValidateDefinition(CreateDefinition(characterId, 1), characterId));
    }

    [Fact]
    public void ValidateDefinition_AcceptsCurrentCatalog()
    {
        // 정적 카탈로그를 바꾸지 않고 배포되는 실제 JSON과 규칙의 일치만 검사한다.
        foreach (int characterId in new[] { 1001, 1002, 1003 })
            CharacterDrawRules.ValidateDefinition(CharacterCatalog.Find(characterId), characterId);
    }

    private static CharacterDefinition CreateDefinition(int characterId, int baseStar)
    {
        return new CharacterDefinition(characterId, "검증용 캐릭터", baseStar,
            AttackType.Physical, BattlePosition.Front, 100, 10, 0, 0, 0);
    }
}
