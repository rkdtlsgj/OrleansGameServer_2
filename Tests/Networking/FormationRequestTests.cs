using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Tests.Networking;

public class FormationRequestTests
{
    [Fact]
    public void GetFormation_RoundTripsPacketWithoutAccountId()
    {
        Guid id = Guid.NewGuid();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new GetFormationRequest(), RequestJsonContext.Default.GetFormationRequest);
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(id, Protocol.GetFormation, payload), output);

        Assert.Equal((ushort)25, BinaryPrimitives.ReadUInt16BigEndian(output.WrittenSpan.Slice(6, 2)));
        var input = new ReadOnlySequence<byte>(output.WrittenMemory);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        Assert.Equal(id, packet.Id);
        Assert.Equal(Protocol.GetFormation, packet.Protocol);
        Assert.IsType<GetFormationRequest>(PacketReader.Deserialize(packet, RequestJsonContext.Default.GetFormationRequest));
    }

    [Theory]
    [InlineData(1001, null, null, 0L)]
    [InlineData(1001, 1002, null, 1L)]
    [InlineData(1001, null, 1003, long.MaxValue)]
    [InlineData(1001, 1002, 1003, 2147483648L)]
    [InlineData(0, -1, null, -1L)]
    public void SetFormation_RoundTripsAllFields(int mainId, int? sub1Id, int? sub2Id, long version)
    {
        var expected = new SetFormationRequest(mainId, sub1Id, sub2Id, version);
        Guid id = Guid.NewGuid();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(expected, RequestJsonContext.Default.SetFormationRequest);
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(id, Protocol.SetFormation, payload), output);

        Assert.Equal((ushort)26, BinaryPrimitives.ReadUInt16BigEndian(output.WrittenSpan.Slice(6, 2)));
        var input = new ReadOnlySequence<byte>(output.WrittenMemory);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        Assert.Equal(id, packet.Id);
        Assert.Equal(Protocol.SetFormation, packet.Protocol);
        // 숫자 범위는 서비스에서 검증한다. 여기서는 null과 long 값을 손실 없이 전달한다.
        Assert.Equal(expected, PacketReader.Deserialize(packet, RequestJsonContext.Default.SetFormationRequest));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":0}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter2Id":null,"ExpectedVersion":0}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":null,"ExpectedVersion":0}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":null,"SubCharacter2Id":null}""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"MainCharacterId":null,"SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":0}""")]
    [InlineData("""{"MainCharacterId":"1001","SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":0}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":"1002","SubCharacter2Id":null,"ExpectedVersion":0}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":null,"SubCharacter2Id":1.5,"ExpectedVersion":0}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":null}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":"0"}""")]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":9223372036854775808}""")]
    [InlineData("""{"MainCharacterId":2147483648,"SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":0}""")]
    public void SetFormation_RejectsMissingOrInvalidFields(string json)
    {
        Assert.Throws<ProtocolException>(() => PacketReader.Deserialize(new PacketView(Guid.NewGuid(), Protocol.SetFormation, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json))), RequestJsonContext.Default.SetFormationRequest));
    }

    [Theory]
    [InlineData("AccountId")]
    [InlineData("BonusRate")]
    [InlineData("MaxHp")]
    public void FormationRequests_RejectClientSuppliedIdentityAndStats(string field)
    {
        string getJson = $$"""{"{{field}}":0}""";
        string setJson = $$"""{"MainCharacterId":1001,"SubCharacter1Id":null,"SubCharacter2Id":null,"ExpectedVersion":0,"{{field}}":0}""";

        Assert.Throws<ProtocolException>(() => PacketReader.Deserialize(new PacketView(Guid.NewGuid(), Protocol.GetFormation, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(getJson))), RequestJsonContext.Default.GetFormationRequest));
        Assert.Throws<ProtocolException>(() => PacketReader.Deserialize(new PacketView(Guid.NewGuid(), Protocol.SetFormation, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(setJson))), RequestJsonContext.Default.SetFormationRequest));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}{}")]
    public void GetFormation_RejectsInvalidJson(string json)
    {
        Assert.Throws<ProtocolException>(() => PacketReader.Deserialize(new PacketView(Guid.NewGuid(), Protocol.GetFormation, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json))), RequestJsonContext.Default.GetFormationRequest));
    }
}
