using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.LoadTests;

// 연결마다 요청 하나의 응답을 받은 뒤 다음 요청을 보낸다.
internal sealed class LoadConnection(TcpClient client) : IAsyncDisposable
{
    private readonly TcpClient _client = client;
    private readonly NetworkStream _stream = client.GetStream();
    private bool _closed;

    internal Action<RequestSample>? Observe { get; set; }
    internal bool IsAvailable => !_closed;

    internal static Task<LoadConnection> ConnectAsync(CancellationToken token) => ConnectAsync(7777, token);

    internal static async Task<LoadConnection> ConnectAsync(int port, CancellationToken token)
    {
        var client = new TcpClient { NoDelay = true };

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            return new(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    internal async Task<T> RequestAsync<T>(Protocol protocol, IRequest request, CancellationToken token)
    {
        if (_closed)
            throw new LoadRequestException("ConnectionUnavailable");

        token.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        bool sent = false;
        bool success = false;
        string? failure = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            Guid id = Guid.NewGuid();
            var type = RequestJsonContext.Default.GetTypeInfo(request.GetType())
                ?? throw new LoadRequestException("UnknownRequest");
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(request, type);
            var output = new ArrayBufferWriter<byte>();
            PacketCodec.Encode(new(id, protocol, payload), output);
            sent = true;
            await _stream.WriteAsync(output.WrittenMemory, timeout.Token);

            byte[] prefix = new byte[PacketCodec.BodySize];
            await _stream.ReadExactlyAsync(prefix, timeout.Token);
            ValidatePrefix(prefix);
            int bodyLength = BinaryPrimitives.ReadInt32BigEndian(prefix);
            byte[] response = new byte[PacketCodec.BodySize + bodyLength];
            prefix.CopyTo(response, 0);
            await _stream.ReadExactlyAsync(response.AsMemory(PacketCodec.BodySize), timeout.Token);
            T data = Decode<T>(response, id, protocol);
            success = true;
            return data;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            failure = "Canceled";
            Close();
            throw new OperationCanceledException("Canceled", token);
        }
        catch (Exception error)
        {
            failure = FailureCode(error);
            // 시간 초과 후에는 늦은 응답을 다음 요청의 응답으로 잘못 읽지 않는다.
            Close();
            throw new LoadRequestException(failure);
        }
        finally
        {
            if (sent)
                Observe?.Invoke(new(protocol.ToString(), started, Stopwatch.GetElapsedTime(started).TotalMilliseconds, success, failure));
        }
    }

    private static void ValidatePrefix(byte[] prefix)
    {
        var input = new ReadOnlySequence<byte>(prefix);
        PacketCodec.TryDecode(ref input, out _);
    }

    private static T Decode<T>(byte[] bytes, Guid expectedId, Protocol expectedProtocol)
    {
        var input = new ReadOnlySequence<byte>(bytes);

        if (!PacketCodec.TryDecode(ref input, out PacketView packet) || !input.IsEmpty)
            throw new LoadRequestException("InvalidPacket");

        if (packet.Id != expectedId)
            throw new LoadRequestException("RequestIdMismatch");

        if (packet.Protocol != expectedProtocol)
            throw new LoadRequestException("ProtocolMismatch");

        using JsonDocument document = JsonDocument.Parse(packet.Payload);
        JsonElement root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Ok", out JsonElement ok) ||
            ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !root.TryGetProperty("ErrorCode", out JsonElement code) || code.ValueKind != JsonValueKind.String ||
            !Enum.TryParse(code.GetString(), out ErrorCode error) || !Enum.IsDefined(error) || code.GetString() != error.ToString() ||
            !root.TryGetProperty("Data", out JsonElement data))
            throw new LoadRequestException("InvalidResponse");

        if (ok.GetBoolean() != (error == ErrorCode.None))
            throw new LoadRequestException("InvalidResponse");

        if (error != ErrorCode.None)
            throw new LoadRequestException($"ServerError:{error}");

        return data.Deserialize<T>() ?? throw new LoadRequestException("InvalidResponse");
    }

    private static string FailureCode(Exception error) => error switch
    {
        LoadRequestException known => known.FailureCode,
        OperationCanceledException => "Timeout",
        EndOfStreamException => "ConnectionClosed",
        ProtocolException => "InvalidPacket",
        JsonException or InvalidOperationException or NotSupportedException => "InvalidResponse",
        IOException or SocketException => "TransportError",
        _ => "RequestError"
    };

    private void Close()
    {
        _closed = true;
        _client.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Close();
        return ValueTask.CompletedTask;
    }
}

// 응답 본문·비밀번호·토큰 대신 고정된 오류 분류만 보고한다.
internal sealed class LoadRequestException(string failureCode) : Exception(failureCode)
{
    internal string FailureCode { get; } = failureCode;
}
