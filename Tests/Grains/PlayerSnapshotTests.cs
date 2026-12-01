using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Grains;

namespace OrleansGameServer.Tests.Grains;

public class PlayerSnapshotTests
{
    [Fact]
    public void OrleansRoundTrip_PreservesDrawPoints()
    {
        // 사용자 입력 전에도 컴파일되도록 JSON으로 준비한다.
        // 결과에 필드가 실제로 있는지도 검사하여 누락을 기본값으로 오인하지 않는다.
        const string payload = """
            {"PlayerId":"00112233-4455-4677-8899-aabbccddeeff","Gold":37,"Elif":11,"StarCandy":9,"DungeonTicket":2,"DrawPoints":9223372036854775807}
            """;
        PlayerSnapshot expected = Assert.IsType<PlayerSnapshot>(
            JsonSerializer.Deserialize<PlayerSnapshot>(payload));

        var services = new ServiceCollection();
        services.AddSerializer(builder => builder.AddAssembly(typeof(PlayerSnapshot).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();

        byte[] bytes = serializer.SerializeToArray(expected);
        PlayerSnapshot actual = serializer.Deserialize<PlayerSnapshot>(bytes);

        Assert.Equal(expected, actual);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(actual));
        Assert.True(json.RootElement.TryGetProperty("DrawPoints", out JsonElement points));
        Assert.Equal(long.MaxValue, points.GetInt64());
        Assert.Equal(Guid.Parse("00112233-4455-4677-8899-aabbccddeeff"), actual.PlayerId);
        Assert.Equal(37L, actual.Gold);
        Assert.Equal(11L, actual.Elif);
        Assert.Equal(9L, actual.StarCandy);
        Assert.Equal(2L, actual.DungeonTicket);
    }
}
