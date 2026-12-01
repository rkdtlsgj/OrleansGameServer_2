using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Networking;

namespace OrleansGameServer.Tests.Networking;

public class StageRequestTests
{
    [Fact]
    public void GetStages_MaterializesEmptyRequestThroughSplitPacket()
    {
        Guid requestId = Guid.NewGuid();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new GetStagesRequest(), RequestJsonContext.Default.GetStagesRequest);
        Assert.Equal("{}", Encoding.UTF8.GetString(payload));
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(requestId, Protocol.GetStages, payload), output);

        Assert.Equal((ushort)28, BinaryPrimitives.ReadUInt16BigEndian(output.WrittenSpan.Slice(6, 2)));
        var input = PacketCodecTests.SequenceFactory.Split(output.WrittenSpan.ToArray(), 10);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        var request = Assert.IsType<OwnedRequest<GetStagesRequest>>(RequestMaterializer.Materialize(packet));
        Assert.Equal(requestId, request.Id);
        Assert.Equal(Protocol.GetStages, request.Protocol);
        Assert.Equal(new GetStagesRequest(), request.Payload);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void BattleStage_MaterializesOperationIdSeparatelyFromPacketId(int stageId)
    {
        Guid requestId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        var expected = new BattleStageRequest(operationId, stageId);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(expected, RequestJsonContext.Default.BattleStageRequest);
        using JsonDocument json = JsonDocument.Parse(payload);
        Assert.Equal(2, json.RootElement.EnumerateObject().Count());
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(requestId, Protocol.BattleStage, payload), output);

        Assert.Equal((ushort)29, BinaryPrimitives.ReadUInt16BigEndian(output.WrittenSpan.Slice(6, 2)));
        var input = PacketCodecTests.SequenceFactory.Split(output.WrittenSpan.ToArray(), 30);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        Assert.True(input.IsEmpty);
        var request = Assert.IsType<OwnedRequest<BattleStageRequest>>(RequestMaterializer.Materialize(packet));
        Assert.Equal(requestId, request.Id);
        Assert.NotEqual(request.Id, request.Payload.OperationId);
        Assert.Equal(Protocol.BattleStage, request.Protocol);
        Assert.Equal(expected, request.Payload);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"StageId":1}""")]
    [InlineData("""{"OperationId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData("""{"OperationId":null,"StageId":1}""")]
    [InlineData("""{"OperationId":"invalid","StageId":1}""")]
    [InlineData("""{"OperationId":"00112233-4455-4677-8899-aabbccddeeff","StageId":null}""")]
    [InlineData("""{"OperationId":"00112233-4455-4677-8899-aabbccddeeff","StageId":"1"}""")]
    [InlineData("""{"OperationId":"00112233-4455-4677-8899-aabbccddeeff","StageId":2147483648}""")]
    public void BattleStage_RejectsMissingOrInvalidFields(string json)
    {
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), Protocol.BattleStage, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)))));
    }

    [Theory]
    [InlineData("AccountId")]
    [InlineData("GoldGranted")]
    [InlineData("ElifGranted")]
    [InlineData("Rewards")]
    [InlineData("IsFirstClear")]
    public void StageRequests_RejectClientSuppliedIdentityAndRewards(string field)
    {
        string getJson = $$"""{"{{field}}":0}""";
        string battleJson = $$"""{"OperationId":"00112233-4455-4677-8899-aabbccddeeff","StageId":1,"{{field}}":0}""";

        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), Protocol.GetStages, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(getJson)))));
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), Protocol.BattleStage, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(battleJson)))));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}{}")]
    public void GetStages_RejectsInvalidJson(string json)
    {
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(
            Guid.NewGuid(), Protocol.GetStages, new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json)))));
    }
}
