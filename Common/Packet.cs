using System.Buffers;

namespace OrleansGameServer.Common.Protocol;

/// <summary>수신 버퍼를 복사하지 않고 참조하는 패킷이다.</summary>
/// <remarks>
/// 다음 PipeReader.AdvanceTo 호출 전까지만 유효하다.
/// 비동기 처리나 Orleans 호출 전에 Payload를 독립적인 요청 객체로 변환해야 한다.
/// ref struct만으로 버퍼 소유자의 수명까지 보장되지는 않는다.
/// </remarks>
public readonly ref struct PacketView
{
    public PacketView(Guid id, Protocol protocol, ReadOnlySequence<byte> payload)
    {
        Id = id;
        Protocol = protocol;
        Payload = payload;
    }

    public Guid Id { get; }
    public Protocol Protocol { get; }
    public ReadOnlySequence<byte> Payload { get; }
}


/// <summary>송신 큐에 보관할 패킷. 송신 완료 전까지 Payload의 원본 메모리를 변경·반환하면 안 된다.</summary>
public readonly record struct Packet(Guid Id, Protocol Protocol, ReadOnlyMemory<byte> Payload);

public record Response(bool Ok, ErrorCode ErrorCode, object? Data);

public class ProtocolException(string code, Exception? exception = null) : Exception(code, exception)
{
    public string Code { get; } = code;
}

