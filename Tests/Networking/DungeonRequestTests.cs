using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Networking;

namespace OrleansGameServer.Tests.Networking;

public class DungeonRequestTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Enter_MaterializesRunIdSeparatelyFromPacketId(int dungeonId)
    {
        Guid requestId = Guid.NewGuid();
        var expected = new EnterDungeonRequest(Guid.NewGuid(), dungeonId);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(expected, RequestJsonContext.Default.EnterDungeonRequest);
        var bytes = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(requestId, Protocol.EnterDungeon, payload), bytes);

        Assert.Equal((ushort)30, BinaryPrimitives.ReadUInt16BigEndian(bytes.WrittenSpan.Slice(6, 2)));
        var input = PacketCodecTests.SequenceFactory.Split(bytes.WrittenSpan.ToArray(), 30);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        var actual = Assert.IsType<OwnedRequest<EnterDungeonRequest>>(RequestMaterializer.Materialize(packet));
        Assert.Equal(requestId, actual.Id);
        Assert.NotEqual(requestId, actual.Payload.RunId);
        Assert.Equal(Protocol.EnterDungeon, actual.Protocol);
        Assert.Equal(expected, actual.Payload);
    }

    [Fact]
    public void Battle_MaterializesOnlyRunId()
    {
        Guid requestId = Guid.NewGuid();
        var expected = new BattleDungeonRequest(Guid.NewGuid());
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(expected, RequestJsonContext.Default.BattleDungeonRequest);
        using JsonDocument json = JsonDocument.Parse(payload);
        Assert.Single(json.RootElement.EnumerateObject());
        var bytes = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(requestId, Protocol.BattleDungeon, payload), bytes);

        Assert.Equal((ushort)31, BinaryPrimitives.ReadUInt16BigEndian(bytes.WrittenSpan.Slice(6, 2)));
        var input = PacketCodecTests.SequenceFactory.Split(bytes.WrittenSpan.ToArray(), 30);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        var actual = Assert.IsType<OwnedRequest<BattleDungeonRequest>>(RequestMaterializer.Materialize(packet));
        Assert.Equal(requestId, actual.Id);
        Assert.NotEqual(requestId, actual.Payload.RunId);
        Assert.Equal(Protocol.BattleDungeon, actual.Protocol);
        Assert.Equal(expected, actual.Payload);
    }

    [Fact]
    public void Resolve_DecodesProtocol32WithOriginalRunAndDungeon()
    {
        Guid packetId = Guid.NewGuid();
        var expected = new ResolveDungeonRequest(Guid.NewGuid(), 4);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(expected, RequestJsonContext.Default.ResolveDungeonRequest);
        using JsonDocument json = JsonDocument.Parse(payload);
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
        Assert.Equal(expected.RunId, json.RootElement.GetProperty("RunId").GetGuid());
        Assert.Equal(expected.DungeonId, json.RootElement.GetProperty("DungeonId").GetInt32());

        var bytes = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(packetId, Protocol.ResolveDungeon, payload), bytes);
        Assert.Equal((ushort)32, BinaryPrimitives.ReadUInt16BigEndian(bytes.WrittenSpan.Slice(6, 2)));
        var input = PacketCodecTests.SequenceFactory.Split(bytes.WrittenSpan.ToArray(), 30);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        var actual = Assert.IsType<OwnedRequest<ResolveDungeonRequest>>(RequestMaterializer.Materialize(packet));
        Assert.Equal((packetId, Protocol.ResolveDungeon, expected), (actual.Id, actual.Protocol, actual.Payload));
    }

    [Theory]
    [InlineData(Protocol.EnterDungeon, "{}")]
    [InlineData(Protocol.EnterDungeon, "null")]
    [InlineData(Protocol.EnterDungeon, "[]")]
    [InlineData(Protocol.EnterDungeon, """{"DungeonId":1}""")]
    [InlineData(Protocol.EnterDungeon, """{"RunId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData(Protocol.EnterDungeon, """{"RunId":null,"DungeonId":1}""")]
    [InlineData(Protocol.EnterDungeon, """{"RunId":"invalid","DungeonId":1}""")]
    [InlineData(Protocol.EnterDungeon, """{"RunId":"00112233-4455-4677-8899-aabbccddeeff","DungeonId":null}""")]
    [InlineData(Protocol.EnterDungeon, """{"RunId":"00112233-4455-4677-8899-aabbccddeeff","DungeonId":"1"}""")]
    [InlineData(Protocol.EnterDungeon, """{"RunId":"00112233-4455-4677-8899-aabbccddeeff","DungeonId":2147483648}""")]
    [InlineData(Protocol.BattleDungeon, "{}")]
    [InlineData(Protocol.BattleDungeon, "null")]
    [InlineData(Protocol.BattleDungeon, "[]")]
    [InlineData(Protocol.BattleDungeon, """{"RunId":null}""")]
    [InlineData(Protocol.BattleDungeon, """{"RunId":"invalid"}""")]
    [InlineData(Protocol.ResolveDungeon, "null")]
    [InlineData(Protocol.ResolveDungeon, """{"DungeonId":4}""")]
    [InlineData(Protocol.ResolveDungeon, """{"RunId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData(Protocol.ResolveDungeon, """{"RunId":"invalid","DungeonId":4}""")]
    [InlineData(Protocol.ResolveDungeon, """{"RunId":"00112233-4455-4677-8899-aabbccddeeff","DungeonId":"4"}""")]
    public void Requests_RejectMissingOrInvalidFields(Protocol protocol, string json)
    {
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), protocol, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)))));
    }

    [Theory]
    [InlineData("AccountId")]
    [InlineData("ConnectionId")]
    [InlineData("MonsterId")]
    [InlineData("Outcome")]
    [InlineData("Reason")]
    [InlineData("GoldGranted")]
    [InlineData("ElifGranted")]
    [InlineData("StarCandyRefunded")]
    [InlineData("TicketsRefunded")]
    [InlineData("Rewards")]
    [InlineData("Refunds")]
    public void Requests_RejectClientSuppliedIdentityOutcomeAndRewards(string field)
    {
        string runAndDungeon = $$"""{"RunId":"00112233-4455-4677-8899-aabbccddeeff","DungeonId":1,"{{field}}":0}""";
        string battle = $$"""{"RunId":"00112233-4455-4677-8899-aabbccddeeff","{{field}}":0}""";

        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), Protocol.EnterDungeon, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(runAndDungeon)))));
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), Protocol.ResolveDungeon, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(runAndDungeon)))));
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), Protocol.BattleDungeon, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(battle)))));
    }

    [Fact]
    public void Receipts_JsonRoundTripPreservesStoredAmountsAndUsesNamedStatus()
    {
        var admission = new DungeonAdmissionInfo(Guid.NewGuid(), 3, DungeonStatus.InProgress, long.MaxValue, 2147483648L, 17, 29);
        var settlement = new DungeonSettlementInfo(admission.RunId, 3, DungeonStatus.Refunded, [],
            [new(RewardType.StarCandy, long.MaxValue), new(RewardType.DungeonTicket, 2147483648L)]);
        string admissionJson = JsonSerializer.Serialize(admission);
        string settlementJson = JsonSerializer.Serialize(settlement);

        Assert.Equal(admission, JsonSerializer.Deserialize<DungeonAdmissionInfo>(admissionJson));
        DungeonSettlementInfo restored = Assert.IsType<DungeonSettlementInfo>(JsonSerializer.Deserialize<DungeonSettlementInfo>(settlementJson));
        Assert.Equal(settlement.Rewards, restored.Rewards);
        Assert.Equal(settlement.Refunds, restored.Refunds);
        Assert.Equal(settlement with { Rewards = restored.Rewards, Refunds = restored.Refunds }, restored);
        using JsonDocument first = JsonDocument.Parse(admissionJson);
        using JsonDocument last = JsonDocument.Parse(settlementJson);
        Assert.Equal("InProgress", first.RootElement.GetProperty("Status").GetString());
        Assert.Equal("Refunded", last.RootElement.GetProperty("Status").GetString());
        Assert.Equal(7, first.RootElement.EnumerateObject().Count());
        Assert.Equal(5, last.RootElement.EnumerateObject().Count());
    }
}
