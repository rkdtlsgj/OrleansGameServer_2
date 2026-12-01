using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class CharacterUpgradeResultTests
{
    [Theory]
    [InlineData(ErrorCode.None, 0L)]
    [InlineData(ErrorCode.None, long.MaxValue)]
    [InlineData(ErrorCode.NotEnoughGold, null)]
    [InlineData(ErrorCode.CharacterStarMismatch, null)]
    public void OrleansRoundTrip_PreservesCharacterErrorAndNullableGold(ErrorCode errorCode, long? gold)
    {
        // DTO 직렬화 필드가 빠졌을 때 값 손실을 검출한다. DB와 Silo는 필요 없다.
        var services = new ServiceCollection();
        services.AddSerializer(builder => builder.AddAssembly(typeof(PlayerCharacterSnapshot).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();

        PlayerCharacterSnapshot? character = errorCode == ErrorCode.None
            ? new(1001, "직렬화 검증 캐릭터", 7, 1, 5, long.MaxValue, 3006477105L, 51, 52, 53, 54)
            : null;
        var expected = new CharacterUpgradeResult(errorCode, character, gold);

        byte[] bytes = serializer.SerializeToArray(expected);
        CharacterUpgradeResult actual = serializer.Deserialize<CharacterUpgradeResult>(bytes);

        Assert.Equal(expected, actual);
    }
}
