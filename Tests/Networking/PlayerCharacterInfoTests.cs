using System.Text.Json;
using OrleansGameServer.Common.Protocol;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Networking;

public sealed class PlayerCharacterInfoTests
{
    [Fact]
    public void JsonRoundTrip_PreservesGrowthAndBalances()
    {
        // 필드 누락, 태생/현재 성급 혼동, 큰 정수의 축소 변환을 잡는다.
        const string payload = """
            {"Character":{"CharacterId":1001,"Name":"임시 수호자","Level":7,
            "BaseStar":1,"CurrentStar":5,"ShardCount":9223372036854775807,
            "MaxHp":3006477105,"PhysicalAttack":42,"MagicAttack":0,
            "PhysicalDefense":28,"MagicDefense":14},"Gold":9223372036854775807}
            """;

        UpgradeCharacterStarInfo? upgrade = JsonSerializer.Deserialize<UpgradeCharacterStarInfo>(payload);
        Assert.NotNull(upgrade);
        Assert.NotNull(upgrade.Character);
        Assert.Equal(1001, upgrade.Character.CharacterId);
        Assert.Equal("임시 수호자", upgrade.Character.Name);
        Assert.Equal(7, upgrade.Character.Level);
        Assert.Equal(1, upgrade.Character.BaseStar);
        Assert.Equal(5, upgrade.Character.CurrentStar);
        Assert.Equal(long.MaxValue, upgrade.Character.ShardCount);
        Assert.Equal(3006477105L, upgrade.Character.MaxHp);
        Assert.Equal(42L, upgrade.Character.PhysicalAttack);
        Assert.Equal(0L, upgrade.Character.MagicAttack);
        Assert.Equal(28L, upgrade.Character.PhysicalDefense);
        Assert.Equal(14L, upgrade.Character.MagicDefense);
        Assert.Equal(long.MaxValue, upgrade.Gold);

        // 실제 응답과 같은 object Data 경계에서도 숫자와 필드 이름을 보존한다.
        var response = new Response(true, ErrorCode.None, upgrade);
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(response));
        Assert.True(json.RootElement.GetProperty("Ok").GetBoolean());
        Assert.Equal("None", json.RootElement.GetProperty("ErrorCode").GetString());
        JsonElement data = json.RootElement.GetProperty("Data");
        Assert.Equal(long.MaxValue, data.GetProperty("Gold").GetInt64());
        Assert.Equal(3006477105L, data.GetProperty("Character").GetProperty("MaxHp").GetInt64());
        Assert.Equal(upgrade, data.Deserialize<UpgradeCharacterStarInfo>());
    }
}
