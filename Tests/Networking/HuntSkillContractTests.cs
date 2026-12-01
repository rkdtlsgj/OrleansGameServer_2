using System.Buffers;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Orleans.Serialization;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;
using OrleansGameServer.Networking;
using ErrorCode = OrleansGameServer.Common.Protocol.ErrorCode;

namespace OrleansGameServer.Tests.Networking;

public class HuntSkillContractTests
{
    [Fact]
    public void SkillInput_RoundTripsPacketGrainAndOldInputWithoutRequiringNewField()
    {
        var request = new FieldHuntRequest(Guid.NewGuid(), 1, FieldHuntAction.Poll)
        {
            Control = new(12, 0, false, false, false) { UseSkill = true }
        };
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request, RequestJsonContext.Default.FieldHuntRequest);
        var bytes = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new(Guid.NewGuid(), Protocol.FieldHunt, payload), bytes);
        var input = new ReadOnlySequence<byte>(bytes.WrittenMemory);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        var owned = Assert.IsType<OwnedRequest<FieldHuntRequest>>(RequestMaterializer.Materialize(packet));
        var grain = Assert.IsType<PlayerHuntControl>(CallDispatcher("ToHuntControl", owned.Payload.Control!));
        PlayerHuntControl copied = RoundTrip(grain);
        Assert.True(copied.UseSkill);
        Assert.Equal(request.Control, copied.ToInfo());

        string old = """{"HuntId":"11111111-1111-4111-8111-111111111111","AttemptNumber":1,"Action":"Poll","Control":{"Sequence":1,"Horizontal":0,"Jump":false,"DropThrough":false,"AutoHunt":false}}""";
        Assert.False(JsonSerializer.Deserialize(old, RequestJsonContext.Default.FieldHuntRequest)!.Control!.UseSkill);
    }

    [Fact]
    public void FieldHistory_PreservesRepeatedSlotsTimingAndCooldownThroughOrleansAndTcpMapping()
    {
        PlayerHuntMonsterHitSnapshot[] history = [new(1, 3, 20) { OccurredAtMs = 100 }, new(2, 3, 20) { OccurredAtMs = 200 }];
        var result = new PlayerFieldHuntResult(ErrorCode.None,
            new(Guid.NewGuid(), 1, 1, "1-1", FieldHuntStatus.Active, 333, 333, 1000, 1, false, 3, 2001, 80)
            {
                RecentMonsterHits = history, LastMonsterHits = [history[^1]], LastMonsterHit = history[^1], SkillCooldownRemainingMs = 9900
            });
        PlayerFieldHuntResult copied = RoundTrip(result);
        Assert.Equal(history, copied.Hunt!.RecentMonsterHits);
        var response = Assert.IsType<Response>(CallDispatcher("ToFieldHuntResponse", copied));
        var info = Assert.IsType<FieldHuntInfo>(response.Data);

        Assert.Equal(9900, info.SkillCooldownRemainingMs);
        Assert.Equal(new long[] { 100, 200 }, info.RecentMonsterHits.Select(hit => hit.OccurredAtMs));
        Assert.Equal(new[] { 3, 3 }, info.RecentMonsterHits.Select(hit => hit.Slot));
        Assert.Equal(info.RecentMonsterHits[^1], info.LastMonsterHit);
        Assert.Equal(info.LastMonsterHit, Assert.Single(info.LastMonsterHits));
    }

    [Fact]
    public void DungeonHistory_PreservesSixHitsAndCooldownThroughOrleansAndTcpMapping()
    {
        PlayerHuntMonsterHitSnapshot[] history = Enumerable.Range(0, 6).Select(index => new PlayerHuntMonsterHitSnapshot(index + 1, 1, 20) { OccurredAtMs = index * 100 }).ToArray();
        var result = new PlayerDungeonSettlementResult(ErrorCode.None,
            new(Guid.NewGuid(), 1, DungeonStatus.InProgress, 0, 0, 0, 0)
            {
                Combat = new(1001, 2003, 0, 500, 333, 333, 380, 500)
                {
                    RecentMonsterHits = history, LastMonsterHits = [history[^1]], LastMonsterHit = history[^1], SkillCooldownRemainingMs = 9500
                }
            });
        PlayerDungeonSettlementResult copied = RoundTrip(result);
        Assert.Equal(history, copied.Settlement!.Combat!.RecentMonsterHits);
        var response = Assert.IsType<Response>(CallDispatcher("ToDungeonSettlementResponse", copied));
        var info = Assert.IsType<DungeonSettlementInfo>(response.Data);

        Assert.Equal(9500, info.Combat!.SkillCooldownRemainingMs);
        Assert.Equal(new long[] { 0, 100, 200, 300, 400, 500 }, info.Combat.RecentMonsterHits.Select(hit => hit.OccurredAtMs));
        Assert.All(info.Combat.RecentMonsterHits, hit => Assert.Equal(20, hit.Damage));
    }

    private static object? CallDispatcher(string method, object argument) =>
        typeof(RequestDispatcher).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [argument]);

    private static T RoundTrip<T>(T value)
    {
        var services = new ServiceCollection();
        services.AddSerializer(builder => builder.AddAssembly(typeof(PlayerFieldHuntResult).Assembly));
        using ServiceProvider provider = services.BuildServiceProvider();
        Serializer serializer = provider.GetRequiredService<Serializer>();
        return serializer.Deserialize<T>(serializer.SerializeToArray(value));
    }
}
