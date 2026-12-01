using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Grains;

public class PlayerBattleResultTests
{
    [Theory]
    [InlineData(BattleOutcome.Victory, long.MaxValue, 0L)]
    [InlineData(BattleOutcome.Defeat, 0L, 2147483648L)]
    [InlineData(BattleOutcome.RoundLimit, 2147483648L, long.MaxValue)]
    public void OrleansRoundTrip_PreservesBattleAndLongHp(BattleOutcome outcome, long playerHp, long enemyHp)
    {
        var expected = new PlayerBattleResult(ErrorCode.None, new(2003, outcome, 100, playerHp, enemyHp));
        Assert.Equal(expected, RoundTrip(expected));
    }

    [Theory]
    [InlineData(ErrorCode.InvalidBattleRequest)]
    [InlineData(ErrorCode.MonsterNotFound)]
    [InlineData(ErrorCode.FormationNotSet)]
    public void OrleansRoundTrip_PreservesFailure(ErrorCode errorCode) => Assert.Equal(new PlayerBattleResult(errorCode, null), RoundTrip(new(errorCode, null)));

    private static PlayerBattleResult RoundTrip(PlayerBattleResult value)
    {
        var services = new ServiceCollection();
        services.AddSerializer(builder => builder.AddAssembly(typeof(PlayerBattleResult).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();
        return serializer.Deserialize<PlayerBattleResult>(serializer.SerializeToArray(value));
    }
}
