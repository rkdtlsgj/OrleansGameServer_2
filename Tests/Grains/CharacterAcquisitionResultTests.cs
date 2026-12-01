using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class CharacterAcquisitionResultTests
{
    [Theory]
    [InlineData(1001, true, 0L, 10L, 1L, 0L)]
    [InlineData(1002, false, 5L, 10L, 1L, 0L)]
    [InlineData(1003, true, 0L, 0L, 0L, 100L)]
    [InlineData(1003, false, long.MaxValue, 0L, 0L, 100L)]
    public void OrleansRoundTrip_PreservesSuccessfulAcquisition(
        int characterId,
        bool isNew,
        long shardsGranted,
        long elifSpent,
        long drawPointsGranted,
        long drawPointsSpent)
    {
        // 최대 조각 수 사례는 지급 규칙이 아닌 long 직렬화 범위를 검사한다.
        var services = new ServiceCollection();
        services.AddSerializer(builder =>
            builder.AddAssembly(typeof(CharacterAcquisitionSnapshot).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();

        var acquisition = new CharacterAcquisitionSnapshot(
            Guid.Parse("7697f775-5e3a-4a60-844e-e084598c5c29"),
            characterId,
            isNew,
            shardsGranted,
            elifSpent,
            drawPointsGranted,
            drawPointsSpent);
        var expected = new CharacterAcquisitionResult(ErrorCode.None, acquisition);

        byte[] bytes = serializer.SerializeToArray(expected);
        CharacterAcquisitionResult actual =
            serializer.Deserialize<CharacterAcquisitionResult>(bytes);

        Assert.Equal(ErrorCode.None, actual.ErrorCode);
        Assert.NotNull(actual.Acquisition);
        Assert.Equal(acquisition, actual.Acquisition);
    }

    [Theory]
    [InlineData(ErrorCode.InvalidDrawRequest)]
    [InlineData(ErrorCode.NotEnoughElif)]
    [InlineData(ErrorCode.CharactersNotInitialized)]
    [InlineData(ErrorCode.InvalidExchangeRequest)]
    [InlineData(ErrorCode.NotEnoughDrawPoints)]
    [InlineData(ErrorCode.AcquisitionRequestConflict)]
    public void OrleansRoundTrip_PreservesFailureWithNoAcquisition(ErrorCode errorCode)
    {
        var services = new ServiceCollection();
        services.AddSerializer(builder =>
            builder.AddAssembly(typeof(CharacterAcquisitionSnapshot).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();
        var expected = new CharacterAcquisitionResult(errorCode, null);

        byte[] bytes = serializer.SerializeToArray(expected);
        CharacterAcquisitionResult actual =
            serializer.Deserialize<CharacterAcquisitionResult>(bytes);

        Assert.Equal(errorCode, actual.ErrorCode);
        Assert.Null(actual.Acquisition);
    }

    [Theory]
    [InlineData(15, "InvalidDrawRequest")]
    [InlineData(16, "NotEnoughElif")]
    [InlineData(17, "CharactersNotInitialized")]
    [InlineData(18, "InvalidExchangeRequest")]
    [InlineData(19, "NotEnoughDrawPoints")]
    [InlineData(20, "AcquisitionRequestConflict")]
    public void ErrorCode_UsesStableNumbersAndJsonNames(ushort number, string name)
    {
        // 서버 내부 Orleans 계약과 TCP 응답의 문자열 오류 이름을 함께 고정한다.
        ErrorCode value = (ErrorCode)number;
        string expectedJson = $"\"{name}\"";

        Assert.Equal(name, Enum.GetName(value));
        Assert.Equal(expectedJson, JsonSerializer.Serialize(value));
        Assert.Equal(value, JsonSerializer.Deserialize<ErrorCode>(expectedJson));
    }
}
