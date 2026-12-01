using System.Text.Json;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Tests.Networking;

public sealed class PlayerInfoTests
{
    [Fact]
    public void JsonRoundTrip_PreservesAllInt64Balances()
    {
        // 응답 필드 누락이나 int/부동소수점 변환으로 재화가 손실되는 회귀를 잡는다.
        const string payload = """
            {"PlayerId":"00112233-4455-4677-8899-aabbccddeeff","Gold":9223372036854775807,"Elif":10,"StarCandy":20,"DungeonTicket":3,"DrawPoints":9223372036854775807}
            """;
        PlayerInfo? player = JsonSerializer.Deserialize<PlayerInfo>(payload);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(player));

        Assert.True(json.RootElement.TryGetProperty("Gold", out JsonElement gold));
        Assert.Equal(long.MaxValue, gold.GetInt64());
        Assert.Equal(10L, json.RootElement.GetProperty("Elif").GetInt64());
        Assert.Equal(20L, json.RootElement.GetProperty("StarCandy").GetInt64());
        Assert.Equal(3L, json.RootElement.GetProperty("DungeonTicket").GetInt64());
        Assert.True(json.RootElement.TryGetProperty("DrawPoints", out JsonElement points));
        Assert.Equal(long.MaxValue, points.GetInt64());
        Assert.Equal(Guid.Parse("00112233-4455-4677-8899-aabbccddeeff"),
            json.RootElement.GetProperty("PlayerId").GetGuid());
    }
}
