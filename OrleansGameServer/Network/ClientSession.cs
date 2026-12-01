using System.IO.Pipelines;
using System.Net.Sockets;
using System.Threading.Channels;
using OrleansGameServer.Common.Protocol;


namespace OrleansGameServer.Networking;

internal class ClientSession
{
    private const int OutboundCapacity = 256;

    private readonly TcpClient _client;

    private readonly Channel<Packet> _outboundPackets;

    private readonly CancellationTokenSource _stop = new();

    private readonly TaskCompletionSource _closeCompleted =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _closed;

    internal Guid ConnectionId { get; } = Guid.NewGuid();

    internal long BindingVersion { get; set; }

    internal bool IsClosed => Volatile.Read(ref _closed) != 0;

    // 계정 매핑이 지워진 뒤에도 입장 당시의 판을 환불할 수 있게 보관한다.
    internal (Guid AccountId, Guid RunId)? Dungeon { get; set; }

    internal Services.YachtConnection? Yacht { get; set; }

    internal ClientSession(TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);

        _client = client;

        _outboundPackets = Channel.CreateBounded<Packet>(new BoundedChannelOptions(OutboundCapacity)
        {
            SingleReader = true,

            SingleWriter = false,

            FullMode = BoundedChannelFullMode.Wait

        });
    }

    internal bool TrySend(Packet packet)
    {
        // 느린 클라이언트 때문에 서버 메모리가 계속 증가하지 않도록 큐가 가득 차면 연결을 닫는다.
        if (_outboundPackets.Writer.TryWrite(packet))
            return true;

        Close();
        return false;
    }

    internal void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        try
        {
            _outboundPackets.Writer.TryComplete();
            _stop.Cancel();
        }
        finally
        {
            // _closed는 종료 시작 표시다. 취소 호출 완료는 별도 신호로 알린다.
            _closeCompleted.TrySetResult();
        }
    }

    internal async Task RunAsync(Func<OwnedRequest, CancellationToken, ValueTask> dispatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatch);

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);

        NetworkStream stream = _client.GetStream();

        PipeReader reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));

        PipeWriter writer = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));

        Task receiveTask = PacketTransport.ReceiveAsync(reader, dispatch, linked.Token);

        Task sendTask = PacketTransport.SendAsync(writer, _outboundPackets.Reader, linked.Token);

        try
        {
            //하나 끝날때까지 대기
            await Task.WhenAny(receiveTask, sendTask);
        }
        finally
        {
            Close();

            try
            {
                await Task.WhenAll(receiveTask, sendTask);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {

            }
            finally
            {
                // 다른 스레드의 Close가 Cancel을 마치기 전에는 취소 소스를 해제하지 않는다.
                await _closeCompleted.Task;
                _client.Dispose();
                _stop.Dispose();
            }
        }


    }
}
