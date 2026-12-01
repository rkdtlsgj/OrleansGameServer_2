using System.Text.Json;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Networking;

public class CharacterAcquisitionInfoTests
{
    [Theory]
    [InlineData(true, 0L, 10L, 1L, 0L)]
    [InlineData(false, 20L, 10L, 1L, 0L)]
    [InlineData(true, 0L, 0L, 0L, 100L)]
    [InlineData(false, long.MaxValue, 0L, 0L, 100L)]
    public void JsonRoundTrip_PreservesHistoricalDeltas(
        bool isNew, long shards, long elifSpent, long pointsGranted, long pointsSpent)
    {
        // 큰 조각 값은 지급 규칙이 아니라 long 직렬화 범위를 확인하는 입력이다.
        string rewardType = isNew ? "Character" : "CharacterShard";
        long amount = isNew ? 1 : shards;
        string points = pointsGranted > 0 ? $$""",{"Type":"DrawPoints","Amount":{{pointsGranted}},"CharacterId":null}""" : "";
        string payload = $$"""
            {"OperationId":"01900000-0000-7000-8000-000000000001","CharacterId":1003,
            "IsNew":{{(isNew ? "true" : "false")}},"ElifSpent":{{elifSpent}},"DrawPointsSpent":{{pointsSpent}},
            "Rewards":[{"Type":"{{rewardType}}","Amount":{{amount}},"CharacterId":1003}{{points}}]}
            """;

        CharacterAcquisitionInfo? info = JsonSerializer.Deserialize<CharacterAcquisitionInfo>(payload);
        Assert.NotNull(info);
        Assert.Equal(Guid.Parse("01900000-0000-7000-8000-000000000001"), info.OperationId);
        Assert.Equal(1003, info.CharacterId);
        Assert.Equal(isNew, info.IsNew);
        Assert.Equal(elifSpent, info.ElifSpent);
        Assert.Equal(pointsSpent, info.DrawPointsSpent);
        Assert.Equal(new RewardItem(isNew ? RewardType.Character : RewardType.CharacterShard, amount, 1003), info.Rewards[0]);
        Assert.Equal(pointsGranted > 0 ? 2 : 1, info.Rewards.Length);

        if (pointsGranted > 0)
            Assert.Equal(new RewardItem(RewardType.DrawPoints, pointsGranted), info.Rewards[1]);

        var response = new Response(true, ErrorCode.None, info);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(response));
        Assert.True(json.RootElement.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", json.RootElement.GetProperty("ErrorCode").GetString());
        JsonElement data = json.RootElement.GetProperty("Data");
        Assert.Equal(6, data.EnumerateObject().Count());
        Assert.Equal(info.OperationId, data.GetProperty("OperationId").GetGuid());
        Assert.Equal(1003, data.GetProperty("CharacterId").GetInt32());
        Assert.Equal(isNew, data.GetProperty("IsNew").GetBoolean());
        Assert.Equal(elifSpent, data.GetProperty("ElifSpent").GetInt64());
        Assert.Equal(pointsSpent, data.GetProperty("DrawPointsSpent").GetInt64());
        Assert.Equal(rewardType, data.GetProperty("Rewards")[0].GetProperty("Type").GetString());
        Assert.False(data.TryGetProperty("ShardsGranted", out _));
        Assert.False(data.TryGetProperty("DrawPointsGranted", out _));
        CharacterAcquisitionInfo restored = Assert.IsType<CharacterAcquisitionInfo>(data.Deserialize<CharacterAcquisitionInfo>());
        Assert.Equal(info.Rewards, restored.Rewards);
        Assert.Equal(info with { Rewards = restored.Rewards }, restored);
    }
}
