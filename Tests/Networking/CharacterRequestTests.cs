using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Buffers.Binary;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Tests.Networking;

public class CharacterRequestTests
{
    [Theory]
    [InlineData("00112233-4455-4677-8899-aabbccddeeff")]
    [InlineData("01900000-0000-7000-8000-000000000001")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void DrawCharacter_RoundTripsPacketAndOperationId(string operationId)
    {
        var expected = new DrawCharacterRequest(Guid.Parse(operationId));
        Guid packetId = Guid.NewGuid();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            expected, RequestJsonContext.Default.DrawCharacterRequest);
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(packetId, Protocol.DrawCharacter, payload), output);

        // 공개 와이어 번호와 본문 ID를 전송 ID와 별개로 유지한다.
        Assert.Equal((ushort)23, BinaryPrimitives.ReadUInt16BigEndian(output.WrittenSpan.Slice(6, 2)));
        var input = new ReadOnlySequence<byte>(output.WrittenMemory);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        Assert.Equal(packetId, packet.Id);
        Assert.Equal(Protocol.DrawCharacter, packet.Protocol);
        Assert.Equal(expected, PacketReader.Deserialize(
            packet, RequestJsonContext.Default.DrawCharacterRequest));
    }

    [Theory]
    [InlineData("00112233-4455-4677-8899-aabbccddeeff", 1001)]
    [InlineData("01900000-0000-7000-8000-000000000001", 1003)]
    [InlineData("00000000-0000-0000-0000-000000000000", 0)]
    public void ExchangeCharacter_RoundTripsPacketAndSelection(string operationId, int characterId)
    {
        var expected = new ExchangeCharacterRequest(Guid.Parse(operationId), characterId);
        Guid packetId = Guid.NewGuid();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
            expected, RequestJsonContext.Default.ExchangeCharacterRequest);
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(packetId, Protocol.ExchangeCharacter, payload), output);

        Assert.Equal((ushort)24, BinaryPrimitives.ReadUInt16BigEndian(output.WrittenSpan.Slice(6, 2)));
        var input = new ReadOnlySequence<byte>(output.WrittenMemory);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        Assert.Equal(packetId, packet.Id);
        Assert.Equal(Protocol.ExchangeCharacter, packet.Protocol);
        // 빈 ID와 0은 JSON으로 읽되, 실제 거부는 서비스의 업무 검증에 맡긴다.
        Assert.Equal(expected, PacketReader.Deserialize(
            packet, RequestJsonContext.Default.ExchangeCharacterRequest));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"DrawId":null}""")]
    [InlineData("""{"DrawId":"not-a-guid"}""")]
    [InlineData("""{"DrawId":1}""")]
    [InlineData("""{"DrawId":"00112233-4455-4677-8899-aabbccddeeff"}{}""")]
    [InlineData("""{"DrawId":"00112233-4455-4677-8899-aabbccddeeff","CharacterId":1003}""")]
    public void DrawCharacter_RejectsMissingOrInvalidFields(string json)
    {
        Assert.Throws<ProtocolException>(() =>
        {
            var packet = new PacketView(Guid.NewGuid(), Protocol.DrawCharacter,
                new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)));
            PacketReader.Deserialize(packet, RequestJsonContext.Default.DrawCharacterRequest);
        });
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"CharacterId":1003}""")]
    [InlineData("""{"ExchangeId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData("""{"ExchangeId":null,"CharacterId":1003}""")]
    [InlineData("""{"ExchangeId":"not-a-guid","CharacterId":1003}""")]
    [InlineData("""{"ExchangeId":1,"CharacterId":1003}""")]
    [InlineData("""{"ExchangeId":"00112233-4455-4677-8899-aabbccddeeff","CharacterId":null}""")]
    [InlineData("""{"ExchangeId":"00112233-4455-4677-8899-aabbccddeeff","CharacterId":"1003"}""")]
    [InlineData("""{"ExchangeId":"00112233-4455-4677-8899-aabbccddeeff","CharacterId":1.5}""")]
    [InlineData("""{"ExchangeId":"00112233-4455-4677-8899-aabbccddeeff","CharacterId":2147483648}""")]
    public void ExchangeCharacter_RejectsMissingOrInvalidFields(string json)
    {
        Assert.Throws<ProtocolException>(() =>
        {
            var packet = new PacketView(Guid.NewGuid(), Protocol.ExchangeCharacter,
                new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)));
            PacketReader.Deserialize(packet, RequestJsonContext.Default.ExchangeCharacterRequest);
        });
    }

    [Theory]
    [InlineData("AccountId")]
    [InlineData("ElifSpent")]
    [InlineData("DrawPointsGranted")]
    [InlineData("Rewards")]
    [InlineData("DrawPointsSpent")]
    public void AcquisitionRequests_RejectExtraFields(string extraField)
    {
        string drawJson = $$"""{"DrawId":"00112233-4455-4677-8899-aabbccddeeff","{{extraField}}":0}""";
        string exchangeJson = $$"""{"ExchangeId":"00112233-4455-4677-8899-aabbccddeeff","CharacterId":1003,"{{extraField}}":0}""";

        Assert.Throws<ProtocolException>(() =>
        {
            var packet = new PacketView(Guid.NewGuid(), Protocol.DrawCharacter,
                new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(drawJson)));
            PacketReader.Deserialize(packet, RequestJsonContext.Default.DrawCharacterRequest);
        });
        Assert.Throws<ProtocolException>(() =>
        {
            var packet = new PacketView(Guid.NewGuid(), Protocol.ExchangeCharacter,
                new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(exchangeJson)));
            PacketReader.Deserialize(packet, RequestJsonContext.Default.ExchangeCharacterRequest);
        });
    }

    [Fact]
    public void GetCharacters_AcceptsEmptyObject()
    {
        var packet = new PacketView(Guid.NewGuid(), Protocol.GetCharacters,
            new ReadOnlySequence<byte>("{}"u8.ToArray()));

        Assert.IsType<GetCharactersRequest>(
            PacketReader.Deserialize(packet, RequestJsonContext.Default.GetCharactersRequest));
    }

    [Theory]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":1}""", 1001, 1)]
    [InlineData("""{"CharacterId":1003,"ExpectedCurrentStar":5}""", 1003, 5)]
    [InlineData("""{"CharacterId":0,"ExpectedCurrentStar":0}""", 0, 0)]
    public void UpgradeCharacterStar_ReadsBothFields(string json, int characterId, int expectedStar)
    {
        var packet = new PacketView(Guid.NewGuid(), Protocol.UpgradeCharacterStar,
            new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)));

        UpgradeCharacterStarRequest request = PacketReader.Deserialize(
            packet, RequestJsonContext.Default.UpgradeCharacterStarRequest);

        // JSON 형식 검증과 서비스의 숫자 범위 검증을 구분한다. 0도 여기서는 읽을 수 있다.
        Assert.Equal(new UpgradeCharacterStarRequest(characterId, expectedStar), request);
    }

    [Theory]
    [InlineData("""{"AccountId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData("""{"CharacterId":1001}""")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}{}")]
    public void GetCharacters_RejectsFieldsAndInvalidJson(string json)
    {
        Assert.Throws<ProtocolException>(() =>
        {
            var packet = new PacketView(Guid.NewGuid(), Protocol.GetCharacters,
                new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)));
            PacketReader.Deserialize(packet, RequestJsonContext.Default.GetCharactersRequest);
        });
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"CharacterId":1001}""")]
    [InlineData("""{"ExpectedCurrentStar":1}""")]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":1,"AccountId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":1,"GoldCost":0}""")]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":1,"ShardCost":0}""")]
    [InlineData("null")]
    [InlineData("""{"CharacterId":null,"ExpectedCurrentStar":1}""")]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":null}""")]
    [InlineData("""{"CharacterId":"1001","ExpectedCurrentStar":1}""")]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":"1"}""")]
    [InlineData("""{"CharacterId":1.5,"ExpectedCurrentStar":1}""")]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":1.5}""")]
    [InlineData("""{"CharacterId":2147483648,"ExpectedCurrentStar":1}""")]
    [InlineData("""{"CharacterId":1001,"ExpectedCurrentStar":2147483648}""")]
    public void UpgradeCharacterStar_RejectsMissingExtraOrInvalidFields(string json)
    {
        Assert.Throws<ProtocolException>(() =>
        {
            var packet = new PacketView(Guid.NewGuid(), Protocol.UpgradeCharacterStar,
                new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)));
            PacketReader.Deserialize(packet, RequestJsonContext.Default.UpgradeCharacterStarRequest);
        });
    }
}
