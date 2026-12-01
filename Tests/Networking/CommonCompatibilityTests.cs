using System.Buffers;
using System.Text;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Tests.Networking;

public sealed class CommonCompatibilityTests
{
    // 인코더로 만들지 않은 기준 패킷: 길이 22 + 버전 1 + Ping 1 + RFC UUID + {}.
    private static byte[] CreateWirePacket() => Convert.FromHexString("000000160001000100112233445546778899AABBCCDDEEFF7B7D");

    [Fact]
    public void Encode_MatchesIndependentNetworkByteOrder()
    {
        var packet = new Packet(Guid.Parse("00112233-4455-4677-8899-aabbccddeeff"), Protocol.Ping, "{}"u8.ToArray());
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(packet, output);
        Assert.Equal(CreateWirePacket(), output.WrittenSpan.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(15)]
    [InlineData(25)]
    public void TryDecode_ReadsIndependentWirePacketAcrossSegments(int splitAt)
    {
        var input = PacketCodecTests.SequenceFactory.Split(CreateWirePacket(), splitAt);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.Equal(Guid.Parse("00112233-4455-4677-8899-aabbccddeeff"), packet.Id);
        Assert.Equal(Protocol.Ping, packet.Protocol);
        Assert.Equal("{}"u8.ToArray(), packet.Payload.ToArray());
        Assert.True(input.IsEmpty);
    }

    [Theory]
    [InlineData(5, 2)] // 지원하지 않는 버전
    [InlineData(7, 2)] // 등록되지 않은 프로토콜
    [InlineData(14, 0x77)] // UUID v7은 요청 ID로 허용하지 않음
    [InlineData(16, 0x48)] // RFC variant 위반
    public void TryDecode_RejectsInvalidHeaderWithoutConsumingInput(int offset, byte value)
    {
        byte[] bytes = CreateWirePacket();
        bytes[offset] = value;
        var input = new ReadOnlySequence<byte>(bytes);
        var original = input;
        Assert.Throws<ProtocolException>(() => PacketCodec.TryDecode(ref input, out _));
        Assert.Equal(original.Start, input.Start);
        Assert.Equal(original.End, input.End);
    }

    [Fact]
    public void Encode_RejectsNullWriter()
    {
        var packet = new Packet(Guid.NewGuid(), Protocol.Ping, ReadOnlyMemory<byte>.Empty);
        Assert.Throws<ArgumentNullException>(() => PacketCodec.Encode(packet, null!));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"MonsterId\":2001,\"Extra\":true}")]
    [InlineData("{\"MonsterId\":2001} {}")]
    [InlineData("{\"MonsterId\":null}")]
    [InlineData("null")]
    public void PacketReader_RejectsInvalidBattleJson(string json)
    {
        Assert.Throws<ProtocolException>(() => ReadBattleRequest(json));
    }

    [Fact]
    public void PacketReader_UsesGeneratedBattleMetadata()
    {
        var request = ReadBattleRequest("{\"MonsterId\":2001}");
        Assert.Equal(2001, request.MonsterId);
        Assert.Equal("{\"MonsterId\":2001}", JsonSerializer.Serialize(request, RequestJsonContext.Default.SimulateBattleRequest));
    }

    [Fact]
    public void PacketReader_AcceptsExplicitNullFormationSlots()
    {
        byte[] payload = "{\"MainCharacterId\":1001,\"SubCharacter1Id\":null,\"SubCharacter2Id\":null,\"ExpectedVersion\":3}"u8.ToArray();
        var packet = new PacketView(Guid.NewGuid(), Protocol.SetFormation, new ReadOnlySequence<byte>(payload));
        var request = PacketReader.Deserialize(packet, RequestJsonContext.Default.SetFormationRequest);
        Assert.Equal(1001, request.MainCharacterId);
        Assert.Null(request.SubCharacter1Id);
        Assert.Null(request.SubCharacter2Id);
        Assert.Equal(3, request.ExpectedVersion);
    }

    private static SimulateBattleRequest ReadBattleRequest(string json)
    {
        var packet = new PacketView(Guid.NewGuid(), Protocol.SimulateBattle, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)));
        return PacketReader.Deserialize(packet, RequestJsonContext.Default.SimulateBattleRequest);
    }
}
