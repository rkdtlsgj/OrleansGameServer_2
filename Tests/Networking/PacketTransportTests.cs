using System.Buffers;
using System.IO.Pipelines;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Networking;

namespace OrleansGameServer.Tests.Networking;

// 실제 수신 파이프를 사용한다. PostgreSQL, Redis, 실행 중인 서버는 필요 없다.
public sealed class PacketTransportTests
{
    [Fact]
    public async Task ReceiveAsync_RejectsInvalidLengthWithoutDispatch()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[4]);
        await pipe.Writer.CompleteAsync();
        bool dispatched = false;

        await Assert.ThrowsAsync<ProtocolException>(() =>
            PacketTransport.ReceiveAsync(pipe.Reader, (_, _) =>
            {
                dispatched = true;
                return ValueTask.CompletedTask;
            }, CancellationToken.None));

        Assert.False(dispatched);
    }

    [Fact]
    public async Task ReceiveAsync_DeliversOwnedRequestsInOrderAcrossAwait()
    {
        var pipe = new Pipe();
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        var bytes = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new Packet(firstId, Protocol.Ping, "{}"u8.ToArray()), bytes);
        PacketCodec.Encode(new Packet(secondId, Protocol.Ping, "{}"u8.ToArray()), bytes);
        await pipe.Writer.WriteAsync(bytes.WrittenMemory);
        await pipe.Writer.CompleteAsync();
        var received = new List<Guid>();

        await PacketTransport.ReceiveAsync(pipe.Reader, async (request, _) =>
        {
            // AdvanceTo 이후 비동기 처리에서도 JSON 객체가 유효해야 한다.
            await Task.Yield();
            var ping = Assert.IsType<OwnedRequest<PingRequest>>(request);
            Assert.NotNull(ping.Payload);
            received.Add(ping.Id);
        }, CancellationToken.None);

        Assert.Equal(new[] { firstId, secondId }, received);
    }

    [Fact]
    public async Task ReceiveAsync_RejectsTruncatedPacketAtEndOfStream()
    {
        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[2]);
        await pipe.Writer.CompleteAsync();

        await Assert.ThrowsAsync<ProtocolException>(() =>
            PacketTransport.ReceiveAsync(pipe.Reader,
                (_, _) => throw new InvalidOperationException("미완성 요청이 전달됐습니다."),
                CancellationToken.None));
    }
}
