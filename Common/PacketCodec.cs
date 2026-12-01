using System.Buffers;
using System.Buffers.Binary;

namespace OrleansGameServer.Common.Protocol;

public static class PacketCodec
{
    public const ushort Version = 1;

    // 기존 공개 이름을 유지한다. 본문 크기가 아니라 본문 길이를 담는 접두사의 바이트 수다.
    public const int BodySize = 4;

    private const int FixedBodySize = 20;
    public const int HeaderSize = BodySize + FixedBodySize;
    public const int MaxPacketLength = 1048576;

    public const int MaxBodyLength = MaxPacketLength - BodySize;
    public const int MaxPayloadLength = MaxPacketLength - HeaderSize;


    //패킷 시작점을 기준으로 위치
    private const int VersionOffset = 4;
    private const int ProtocolOffset = 6;
    private const int IdOffset = 8;

    /// <summary>완성된 패킷 하나를 해석한 경우에만 input을 앞으로 이동한다.</summary>
    /// <returns>수신 데이터가 부족하면 false. 형식 위반은 ProtocolException으로 구분한다.</returns>
    public static bool TryDecode(ref ReadOnlySequence<byte> input, out PacketView packet)
    { 
        //기본 세팅
        packet = default;

        var reader = new SequenceReader<byte>(input);

        //패킷의 길이를 알려주는 데이터 조차 도착안했다면
        if (reader.TryReadBigEndian(out int bodyLength) == false)
            return false;

        if (bodyLength < FixedBodySize || bodyLength > MaxBodyLength)
            throw new ProtocolException("잘못된 길이");

        long packetLength = BodySize + (long)bodyLength;

        //패킷이 다 도착하지 않았다면
        if (input.Length < packetLength)
            return false;

        //헤더만 복사해서 확인
        Span<byte> header = stackalloc byte[HeaderSize];
        input.Slice(0, HeaderSize).CopyTo(header);

        //버전만 복사해서 확인
        ushort version = BinaryPrimitives.ReadUInt16BigEndian(header.Slice(VersionOffset,sizeof(ushort)));

        //서버와 클라의 버전이 다르다면
        if (version != Version)
            throw new ProtocolException("잘못된 버전");

      var protocol = (Protocol)BinaryPrimitives.ReadUInt16BigEndian(header.Slice(ProtocolOffset,sizeof(ushort)));

        if (Enum.IsDefined(typeof(Protocol), protocol) == false)
            throw new ProtocolException("잘못된 프로토콜");

        Span<byte> idBytes = header.Slice(IdOffset, 16);
        ValidateId(idBytes);
        SwapGuidByteOrder(idBytes);

        var id = new Guid(idBytes);

        int payloadLength = bodyLength - FixedBodySize;

        packet = new PacketView(id, protocol, input.Slice(HeaderSize,payloadLength));

        input = input.Slice(packetLength);

        return true;
    }

    public static void Encode(Packet packet, IBufferWriter<byte> output)
    {

        if (output is null) 
            throw new ArgumentNullException(nameof(output));

        if (Enum.IsDefined(typeof(Protocol), packet.Protocol) == false)
            throw new ProtocolException("존재하지 않는 Protocol");

        Span<byte> idBytes = stackalloc byte[16];
        packet.Id.TryWriteBytes(idBytes);
        SwapGuidByteOrder(idBytes);
        ValidateId(idBytes);


        long packetLength = HeaderSize + (long)packet.Payload.Length;

        if (packetLength > MaxPacketLength)
            throw new ProtocolException("패킷이크다");

        int bodyLength = checked((int)packetLength - BodySize);

        Span<byte> header = output.GetSpan(HeaderSize).Slice(0, HeaderSize);

        BinaryPrimitives.WriteInt32BigEndian(header,bodyLength);
        BinaryPrimitives.WriteUInt16BigEndian(header.Slice(VersionOffset,sizeof(ushort)), Version);
        BinaryPrimitives.WriteUInt16BigEndian(header.Slice(ProtocolOffset, sizeof(ushort)), (ushort)packet.Protocol);

        idBytes.CopyTo(header.Slice(IdOffset, 16));

        output.Advance(HeaderSize);

        output.Write(packet.Payload.Span);
    }

    private static void SwapGuidByteOrder(Span<byte> bytes)
    {
        bytes.Slice(0, 4).Reverse();
        bytes.Slice(4, 2).Reverse();
        bytes.Slice(6, 2).Reverse();
    }

    private static void ValidateId(ReadOnlySpan<byte> idBytes)
    {
        // 와이어 버전 1의 요청 ID는 RFC variant UUID v4이다. 계정 ID(v7)와는 다른 계약이다.
        bool isVersion = (idBytes[6] & 0xf0) == 0x40;

        bool isRfcVariant = (idBytes[8] & 0xc0) == 0x80;

        if (isVersion  == false|| isRfcVariant == false)
            throw new ProtocolException("잘못된 패킷 ID");
    }
}
