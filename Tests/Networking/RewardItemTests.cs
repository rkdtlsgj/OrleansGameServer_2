using System.Text.Json;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Tests.Networking;

public class RewardItemTests
{
    [Theory]
    [InlineData(RewardType.Gold, 1, null)]
    [InlineData(RewardType.Elif, 2, null)]
    [InlineData(RewardType.StarCandy, 3, null)]
    [InlineData(RewardType.DungeonTicket, 4, null)]
    [InlineData(RewardType.DrawPoints, 5, null)]
    [InlineData(RewardType.Character, 6, 1003)]
    [InlineData(RewardType.CharacterShard, 7, 1003)]
    public void JsonRoundTrip_PreservesKindAmountAndOptionalCharacter(RewardType type, int value, int? characterId)
    {
        Assert.Equal(value, (int)type);
        var reward = new RewardItem(type, long.MaxValue, characterId);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(reward));
        Assert.Equal(type.ToString(), json.RootElement.GetProperty("Type").GetString());
        Assert.Equal(long.MaxValue, json.RootElement.GetProperty("Amount").GetInt64());
        Assert.Equal(reward, json.RootElement.Deserialize<RewardItem>());
    }

    [Theory]
    [InlineData(DungeonStatus.Cleared, RewardType.Gold, 10L)]
    [InlineData(DungeonStatus.Refunded, RewardType.StarCandy, 10L)]
    [InlineData(DungeonStatus.Refunded, RewardType.DungeonTicket, 1L)]
    public void DungeonSettlement_KeepsGrantedRewardsSeparateFromRefunds(DungeonStatus status, RewardType type, long amount)
    {
        RewardItem[] items = [new(type, amount)];
        var info = new DungeonSettlementInfo(Guid.NewGuid(), 1, status,
            status == DungeonStatus.Cleared ? items : [], status == DungeonStatus.Refunded ? items : []);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(info));
        DungeonSettlementInfo restored = Assert.IsType<DungeonSettlementInfo>(json.RootElement.Deserialize<DungeonSettlementInfo>());
        Assert.Equal(info.Rewards, restored.Rewards);
        Assert.Equal(info.Refunds, restored.Refunds);
        Assert.Equal(info with { Rewards = restored.Rewards, Refunds = restored.Refunds }, restored);
        Assert.False(json.RootElement.TryGetProperty("GoldGranted", out _));
        Assert.False(json.RootElement.TryGetProperty("StarCandyRefunded", out _));
    }
}
