using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Grains;
using OrleansGameServer.Networking;
using OrleansGameServer.Services;
using IRequest = OrleansGameServer.Common.Protocol.IRequest;

namespace OrleansGameServer.Tests.Networking;

public sealed class YachtProtocolTests
{
    [Theory]
    [InlineData(Protocol.JoinYacht)]
    [InlineData(Protocol.GetYacht)]
    [InlineData(Protocol.CancelYacht)]
    [InlineData(Protocol.RollYacht)]
    [InlineData(Protocol.ScoreYacht)]
    [InlineData(Protocol.LeaveYacht)]
    public void Request_RoundTripsThroughPacketAndMaterializer(Protocol protocol)
    {
        Guid referenceId = Guid.NewGuid();

        switch (protocol)
        {
            case Protocol.JoinYacht: AssertRoundTrip(protocol, new JoinYachtRequest()); break;
            case Protocol.GetYacht: AssertRoundTrip(protocol, new GetYachtRequest()); break;
            case Protocol.CancelYacht: AssertRoundTrip(protocol, new CancelYachtRequest(referenceId)); break;
            case Protocol.RollYacht: AssertRoundTrip(protocol, new RollYachtRequest(referenceId, long.MaxValue, 31)); break;
            case Protocol.ScoreYacht: AssertRoundTrip(protocol, new ScoreYachtRequest(referenceId, long.MaxValue, YachtScoreCategory.Yacht)); break;
            case Protocol.LeaveYacht: AssertRoundTrip(protocol, new LeaveYachtRequest(referenceId)); break;
        }
    }

    [Theory]
    [InlineData(Protocol.CancelYacht, "{}")]
    [InlineData(Protocol.LeaveYacht, "{}")]
    [InlineData(Protocol.RollYacht, """{"ExpectedVersion":1,"HeldDiceMask":0}""")]
    [InlineData(Protocol.RollYacht, """{"RoomId":"00112233-4455-4677-8899-aabbccddeeff","HeldDiceMask":0}""")]
    [InlineData(Protocol.RollYacht, """{"RoomId":"00112233-4455-4677-8899-aabbccddeeff","ExpectedVersion":1}""")]
    [InlineData(Protocol.ScoreYacht, """{"ExpectedVersion":1,"Category":0}""")]
    [InlineData(Protocol.ScoreYacht, """{"RoomId":"00112233-4455-4677-8899-aabbccddeeff","Category":0}""")]
    [InlineData(Protocol.ScoreYacht, """{"RoomId":"00112233-4455-4677-8899-aabbccddeeff","ExpectedVersion":1}""")]
    public void Request_RejectsMissingRequiredFields(Protocol protocol, string json)
    {
        ProtocolException error = Assert.Throws<ProtocolException>(() => Materialize(protocol, json));
        Assert.IsType<JsonException>(error.InnerException);
    }

    [Theory]
    [InlineData(Protocol.JoinYacht, "{}")]
    [InlineData(Protocol.GetYacht, "{}")]
    [InlineData(Protocol.CancelYacht, """{"TicketId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData(Protocol.LeaveYacht, """{"RoomId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData(Protocol.RollYacht, """{"RoomId":"00112233-4455-4677-8899-aabbccddeeff","ExpectedVersion":1,"HeldDiceMask":0}""")]
    [InlineData(Protocol.ScoreYacht, """{"RoomId":"00112233-4455-4677-8899-aabbccddeeff","ExpectedVersion":1,"Category":0}""")]
    public void Request_RejectsClientSuppliedIdentity(Protocol protocol, string json)
    {
        foreach (string field in new[] { "AccountId", "ConnectionId", "BindingVersion" })
        {
            var payload = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
            payload[field] = field == "BindingVersion" ? JsonSerializer.SerializeToElement(1L) : JsonSerializer.SerializeToElement(Guid.NewGuid());
            ProtocolException error = Assert.Throws<ProtocolException>(() => Materialize(protocol, JsonSerializer.Serialize(payload)));
            Assert.IsType<JsonException>(error.InnerException);
        }
    }

    [Fact]
    public void EnumMappings_PreserveNamesAndNumericValues()
    {
        AssertEnumMapping<YachtScoreCategory, YachtCategory>();
        AssertEnumMapping<YachtMatchState, YachtMatchStatus>();
        AssertEnumMapping<YachtGameState, YachtStatus>();
        AssertEnumMapping<YachtFinishReason, YachtEndReason>();
    }

    [Fact]
    public void Response_RoundTripsNullableScoresAndReconnectTime()
    {
        Guid playerId = Guid.NewGuid();
        int?[] scores = [3, null, 0, null, null, null, null, null, null, null, null, null];
        var info = new YachtInfo(YachtMatchState.Matched, Guid.NewGuid(), Guid.NewGuid(),
            new(YachtGameState.WaitingForReconnect, 7, 2, playerId, 2, [1, 2, 3, 4, 5],
                [new(playerId, scores, 3, false, 29_999)], null, null, 5));
        string json = JsonSerializer.Serialize(new Response(false, Common.Protocol.ErrorCode.YachtWaitingForReconnect, info));
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        YachtInfo actual = root.GetProperty("Data").Deserialize<YachtInfo>()!;

        Assert.False(root.GetProperty("Ok").GetBoolean());
        Assert.Equal("YachtWaitingForReconnect", root.GetProperty("ErrorCode").GetString());
        Assert.Equal("WaitingForReconnect", root.GetProperty("Data").GetProperty("Game").GetProperty("Status").GetString());
        Assert.Equal(info.Status, actual.Status);
        Assert.Equal(info.TicketId, actual.TicketId);
        Assert.Equal(info.RoomId, actual.RoomId);
        Assert.Equal(info.Game!.Dice, actual.Game!.Dice);
        Assert.Equal(5, actual.Game.LastHeldDiceMask);
        Assert.Equal(scores, actual.Game.Players[0].Scores);
        Assert.Equal(29_999L, actual.Game.Players[0].ReconnectRemainingMilliseconds);
        Assert.Null(actual.Game.WinnerId);
        Assert.Null(actual.Game.EndReason);
    }

    [Fact]
    public void OlderResponse_WithoutLastHeldDiceMaskDefaultsToNoHolds()
    {
        string json = """{"Status":"Playing","Version":2,"TurnNumber":1,"CurrentPlayerId":null,"RollCount":1,"Dice":[1,2,3,4,5],"Players":[],"WinnerId":null,"EndReason":null}""";
        YachtGameInfo actual = JsonSerializer.Deserialize<YachtGameInfo>(json)!;
        Assert.Equal(0, actual.LastHeldDiceMask);
    }

    private static void AssertRoundTrip<TRequest>(Protocol protocol, TRequest expected) where TRequest : IRequest
    {
        Guid requestId = Guid.NewGuid();
        var typeInfo = (JsonTypeInfo<TRequest>)RequestJsonContext.Default.GetTypeInfo(typeof(TRequest))!;
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(requestId, protocol, JsonSerializer.SerializeToUtf8Bytes(expected, typeInfo)), output);
        byte[] bytes = output.WrittenSpan.ToArray();
        var remaining = new ReadOnlySequence<byte>(bytes);
        Assert.True(PacketCodec.TryDecode(ref remaining, out PacketView packet));
        Assert.True(remaining.IsEmpty);
        var actual = Assert.IsType<OwnedRequest<TRequest>>(RequestMaterializer.Materialize(packet));

        // 파이프의 원본 버퍼가 바뀌어도 요청 객체의 값은 유지된다.
        bytes.AsSpan().Clear();
        Assert.Equal(requestId, actual.Id);
        Assert.Equal(protocol, actual.Protocol);
        Assert.Equal(expected, actual.Payload);
    }

    private static OwnedRequest Materialize(Protocol protocol, string json) => RequestMaterializer.Materialize(
        new PacketView(Guid.NewGuid(), protocol, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json))));

    private static void AssertEnumMapping<TWire, TServer>() where TWire : struct, Enum where TServer : struct, Enum
    {
        Assert.Equal(Enum.GetNames<TWire>(), Enum.GetNames<TServer>());
        Assert.Equal(Enum.GetValues<TWire>().Select(value => Convert.ToInt32(value)), Enum.GetValues<TServer>().Select(value => Convert.ToInt32(value)));
    }
}
