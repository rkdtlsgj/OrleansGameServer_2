using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class PlayerFormationResultTests
{
    [Theory]
    [InlineData(null, null, 1L)]
    [InlineData(1002, null, 2L)]
    [InlineData(null, 1003, 3L)]
    [InlineData(1002, 1003, long.MaxValue)]
    public void OrleansRoundTrip_PreservesSlotsVersionAndFinalStats(
        int? subCharacter1Id,
        int? subCharacter2Id,
        long version)
    {
        // 직렬화 필드 누락과 값 손실을 검사한다. 실제 능력치 계산과 DB는 사용하지 않는다.
        var services = new ServiceCollection();
        services.AddSerializer(builder =>
            builder.AddAssembly(typeof(PlayerFormationSnapshot).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();

        var formation = new PlayerFormationSnapshot(
            1001,
            subCharacter1Id,
            subCharacter2Id,
            version,
            long.MaxValue,
            3006477105L,
            3006477106L,
            3006477107L,
            3006477108L);
        var expected = new PlayerFormationResult(ErrorCode.None, formation);

        byte[] bytes = serializer.SerializeToArray(expected);
        PlayerFormationResult actual = serializer.Deserialize<PlayerFormationResult>(bytes);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(ErrorCode.InvalidFormationRequest)]
    [InlineData(ErrorCode.FormationNotSet)]
    [InlineData(ErrorCode.FormationVersionMismatch)]
    public void OrleansRoundTrip_PreservesFailureWithNoFormation(ErrorCode errorCode)
    {
        var services = new ServiceCollection();
        services.AddSerializer(builder =>
            builder.AddAssembly(typeof(PlayerFormationSnapshot).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();
        var expected = new PlayerFormationResult(errorCode, null);

        byte[] bytes = serializer.SerializeToArray(expected);
        PlayerFormationResult actual = serializer.Deserialize<PlayerFormationResult>(bytes);

        Assert.Equal(errorCode, actual.ErrorCode);
        Assert.Null(actual.Formation);
    }
}
