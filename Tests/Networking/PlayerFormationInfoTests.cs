using System.Text.Json;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Networking;

public class PlayerFormationInfoTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(1002, null)]
    [InlineData(null, 1003)]
    [InlineData(1002, 1003)]
    public void Response_PreservesSlotsAndLongStats(int? sub1Id, int? sub2Id)
    {
        var info = new PlayerFormationInfo(1001, sub1Id, sub2Id, long.MaxValue, long.MaxValue, 2147483648L, 2147483649L, 2147483650L, 2147483651L);
        var response = new Response(true, ErrorCode.None, info);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(response));
        Assert.True(json.RootElement.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", json.RootElement.GetProperty("ErrorCode").GetString());

        JsonElement data = json.RootElement.GetProperty("Data");
        Assert.Equal(9, data.EnumerateObject().Count());
        Assert.Equal(1001, data.GetProperty("MainCharacterId").GetInt32());
        Assert.Equal(sub1Id, data.GetProperty("SubCharacter1Id").Deserialize<int?>());
        Assert.Equal(sub2Id, data.GetProperty("SubCharacter2Id").Deserialize<int?>());
        Assert.Equal(long.MaxValue, data.GetProperty("Version").GetInt64());
        Assert.Equal(long.MaxValue, data.GetProperty("MaxHp").GetInt64());
        Assert.Equal(2147483648L, data.GetProperty("PhysicalAttack").GetInt64());
        Assert.Equal(2147483649L, data.GetProperty("MagicAttack").GetInt64());
        Assert.Equal(2147483650L, data.GetProperty("PhysicalDefense").GetInt64());
        Assert.Equal(2147483651L, data.GetProperty("MagicDefense").GetInt64());
        Assert.Equal(info, data.Deserialize<PlayerFormationInfo>());
    }
}
