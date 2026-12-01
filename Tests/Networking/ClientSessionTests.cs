using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Channels;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Networking;

namespace OrleansGameServer.Tests.Networking;

public sealed class ClientSessionTests
{
    [Fact]
    public async Task RunAsync_WaitsForConcurrentCloseBeforeDisposingCancellationSource()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var peer = new TcpClient();
        using var releaseClose = new ManualResetEventSlim();
        Task? closeTask = null;
        Task? runTask = null;

        try
        {
            await peer.ConnectAsync(IPAddress.Loopback,
                ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token);
            using TcpClient accepted = await listener.AcceptTcpClientAsync(timeout.Token);
            var session = new ClientSession(accepted);
            var closeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            // 제품 코드에 테스트 훅을 추가하지 않고 실제 채널 완료 직후의 Close를 잠시 멈춘다.
            // 원래 채널의 읽기·쓰기 동작은 유지하고 종료 시점만 제어한다.
            var channel = (Channel<Packet>)typeof(ClientSession)
                .GetField("_outboundPackets", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(session)!;
            typeof(Channel<Packet>).GetProperty(nameof(Channel<Packet>.Writer))!
                .SetValue(channel, new PausingWriter(channel.Writer, closeEntered, releaseClose));

            closeTask = Task.Run(session.Close);
            await closeEntered.Task.WaitAsync(timeout.Token);

            // 두 송수신 작업은 이미 취소됐지만, 다른 스레드의 Close는 아직 완료되지 않았다.
            runTask = session.RunAsync((_, _) => ValueTask.CompletedTask, new CancellationToken(canceled: true));
            bool finishedBeforeClose = runTask.IsCompleted;
            releaseClose.Set();

            Exception? error = await Record.ExceptionAsync(() =>
                Task.WhenAll(closeTask, runTask).WaitAsync(timeout.Token));

            Assert.False(finishedBeforeClose);
            Assert.Null(error);
        }
        finally
        {
            releaseClose.Set();
            listener.Stop();

            if (closeTask is not null)
                await Record.ExceptionAsync(() => closeTask.WaitAsync(TimeSpan.FromSeconds(10)));

            if (runTask is not null)
                await Record.ExceptionAsync(() => runTask.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    private sealed class PausingWriter(
        ChannelWriter<Packet> inner,
        TaskCompletionSource entered,
        ManualResetEventSlim release) : ChannelWriter<Packet>
    {
        public override bool TryComplete(Exception? error = null)
        {
            bool completed = inner.TryComplete(error);
            entered.TrySetResult();

            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException("동시 종료 재현 대기 시간이 초과됐습니다.");

            return completed;
        }

        public override bool TryWrite(Packet item) => inner.TryWrite(item);

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            => inner.WaitToWriteAsync(cancellationToken);
    }
}
