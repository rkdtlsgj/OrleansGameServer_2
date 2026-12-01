using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Networking;

namespace OrleansGameServer.Tests.Networking;

public class BattleRequestTests
{
    [Theory]
    [InlineData(2001)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void Materialize_RoundTripsOnlyMonsterIdThroughSplitPacket(int monsterId)
    {
        Guid id = Guid.NewGuid();
        var expected = new SimulateBattleRequest(monsterId);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(expected, RequestJsonContext.Default.SimulateBattleRequest);
        using JsonDocument json = JsonDocument.Parse(payload);
        Assert.Single(json.RootElement.EnumerateObject());
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(id, Protocol.SimulateBattle, payload), output);
        Assert.Equal((ushort)27, BinaryPrimitives.ReadUInt16BigEndian(output.WrittenSpan.Slice(6, 2)));
        var input = PacketCodecTests.SequenceFactory.Split(output.WrittenSpan.ToArray(), 10);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        var request = Assert.IsType<OwnedRequest<SimulateBattleRequest>>(RequestMaterializer.Materialize(packet));
        Assert.Equal(id, request.Id);
        Assert.Equal(Protocol.SimulateBattle, request.Protocol);
        Assert.Equal(expected, request.Payload);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"MonsterId":null}""")]
    [InlineData("""{"MonsterId":"2001"}""")]
    [InlineData("""{"MonsterId":1.5}""")]
    [InlineData("""{"MonsterId":2147483648}""")]
    [InlineData("""{"MonsterId":2001,"AccountId":"00000000-0000-0000-0000-000000000001"}""")]
    [InlineData("""{"MonsterId":2001,"PhysicalAttack":99999}""")]
    [InlineData("""{"MonsterId":2001,"Outcome":"Victory"}""")]
    public void Materialize_RejectsMissingInvalidOrInjectedFields(string json)
    {
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(Guid.NewGuid(), Protocol.SimulateBattle, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)))));
    }
}
