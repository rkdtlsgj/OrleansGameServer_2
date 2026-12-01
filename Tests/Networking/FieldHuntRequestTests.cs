using System.Buffers;
using System.Text;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Networking;

namespace OrleansGameServer.Tests.Networking;

public class FieldHuntRequestTests
{
    [Theory]
    [InlineData(FieldHuntAction.Start)]
    [InlineData(FieldHuntAction.Poll)]
    [InlineData(FieldHuntAction.Next)]
    [InlineData(FieldHuntAction.Stop)]
    public void ActionRoundTripsWithTheHuntAndAttempt(FieldHuntAction action)
    {
        var request = new FieldHuntRequest(Guid.NewGuid(), 1, action);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(request, RequestJsonContext.Default.FieldHuntRequest);
        var bytes = new ArrayBufferWriter<byte>();
        Guid packetId = Guid.NewGuid();
        PacketCodec.Encode(new Packet(packetId, Protocol.FieldHunt, body), bytes);
        var input = PacketCodecTests.SequenceFactory.Split(bytes.WrittenSpan.ToArray(), 30);

        Assert.Equal(33, (int)Protocol.FieldHunt);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        var decoded = Assert.IsType<OwnedRequest<FieldHuntRequest>>(RequestMaterializer.Materialize(packet));
        Assert.Equal(packetId, decoded.Id);
        Assert.Equal(request, decoded.Payload);
    }

    [Theory]
    [InlineData("PlayerHp")]
    [InlineData("Status")]
    [InlineData("AccountId")]
    [InlineData("StageId")]
    public void ClientCannotSetServerCombatState(string field)
    {
        string json = $$"""{"HuntId":"{{Guid.NewGuid()}}","AttemptNumber":1,"Action":"Next","{{field}}":1}""";
        var bytes = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(json));
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(Guid.NewGuid(), Protocol.FieldHunt, bytes)));
    }
}
