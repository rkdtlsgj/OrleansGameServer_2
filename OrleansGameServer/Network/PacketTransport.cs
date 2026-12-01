using System.Buffers;
using System.Threading.Channels;
using System.IO.Pipelines;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Networking;


internal static class PacketTransport
{
    internal static async Task ReceiveAsync(PipeReader reader, Func<OwnedRequest, CancellationToken, ValueTask> dispatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(dispatch);


        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);

                ReadOnlySequence<byte> original = result.Buffer;
                ReadOnlySequence<byte> remaining = original;


                SequencePosition consumed = original.Start;
                SequencePosition examined = original.End;

                OwnedRequest? request = null;
                bool completed = false;

                try
                {
                    if (result.IsCanceled == true)
                        throw new OperationCanceledException(cancellationToken);

                    // 파이프 메모리를 참조하는 PacketView는 이 블록 밖으로 전달하지 않는다.
                    if (PacketCodec.TryDecode(ref remaining, out PacketView packet) == true)
                    {
                        request = RequestMaterializer.Materialize(packet);

                        // 완성된 한 패킷만 소비한다. 나머지는 다음 ReadAsync에서 즉시 처리한다.
                        consumed = remaining.Start;
                        examined = consumed;
                    }
                    else if (result.IsCompleted == true)
                    {
                        //아직 데이터가 남았다면

                        if (original.IsEmpty == false)
                            throw new ProtocolException("불완전한 패킷");

                        consumed = original.End;
                        examined = original.End;
                        completed = true;
                    }
                }
                finally
                {
                    // 이 호출 이후 수신 버퍼를 다시 참조하지 않는다.
                    reader.AdvanceTo(consumed, examined);
                }

                if (completed == true)
                    break;

                if (request is not null)
                    await dispatch(request, cancellationToken);
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }


    internal static async Task SendAsync(PipeWriter writer, ChannelReader<Packet> outbound, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(outbound);

        try
        {
            await foreach (Packet packet in outbound.ReadAllAsync(cancellationToken))
            {
                PacketCodec.Encode(packet, writer);

                FlushResult result = await writer.FlushAsync(cancellationToken);

                if (result.IsCanceled == true)
                    throw new OperationCanceledException(cancellationToken);

                if (result.IsCompleted)
                    break;
            }
        }
        finally
        {
            await writer.CompleteAsync();
        }
    }
}
