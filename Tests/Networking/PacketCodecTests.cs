using System.Buffers;
using OrleansGameServer.Common.Protocol;
using System.Buffers.Binary;

namespace OrleansGameServer.Tests.Networking;

public sealed class PacketCodecTests
{
    [Fact]
    public void EncodeThenDecode_RoundTripsPacket()
    {
        // 준비: 송수신할 패킷
        var expected = new Packet(
            Guid.Parse("00112233-4455-4677-8899-aabbccddeeff"),
            Protocol.Ping,
            "{\"ping\":true}"u8.ToArray());

        // 송신 상황처럼 패킷을 메모리에 기록
        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(expected, output);

        // TCP 수신 버퍼를 흉내 내는 ReadOnlySequence
        var input = new ReadOnlySequence<byte>(
            output.WrittenMemory);

        // 수신한 바이트에서 패킷 하나를 해석
        bool decoded = PacketCodec.TryDecode(
            ref input,
            out PacketView actual);

        Assert.True(decoded);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Protocol, actual.Protocol);
        Assert.Equal(
            expected.Payload.ToArray(),
            actual.Payload.ToArray());

        // 패킷 하나를 정확히 전부 소비했는지 확인
        Assert.True(input.IsEmpty);
    }

    [Theory]
    [InlineData(1)]   // 길이 필드 중간
    [InlineData(5)]   // Version 중간
    [InlineData(7)]   // Protocol 중간
    [InlineData(12)]  // Id 중간
    [InlineData(25)]  // Payload 중간
    public void TryDecode_DecodesPacketSplitAcrossSegments(int splitAt)
    {
        Guid expectedId =
            Guid.Parse("00112233-4455-4677-8899-aabbccddeeff");
        byte[] expectedPayload = "{\"ok\":true}"u8.ToArray();

        var output = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(
            new Packet(expectedId, Protocol.Ping, expectedPayload),
            output);

        byte[] encoded = output.WrittenSpan.ToArray();

        // TCP 데이터가 splitAt 위치에서 두 조각으로 나뉜 상황
        ReadOnlySequence<byte> input =
            SequenceFactory.Split(encoded, splitAt);

        bool decoded = PacketCodec.TryDecode(
            ref input,
            out PacketView actual);

        Assert.True(decoded);
        Assert.Equal(expectedId, actual.Id);
        Assert.Equal(Protocol.Ping, actual.Protocol);
        Assert.Equal(expectedPayload, actual.Payload.ToArray());
        Assert.True(input.IsEmpty);
    }

    internal static class SequenceFactory
    {
        public static ReadOnlySequence<byte> Split(
            byte[] bytes,
            int splitAt)
        {
            var first = new Segment(
                bytes.AsMemory(0, splitAt));

            Segment last = first.Append(
                bytes.AsMemory(splitAt));

            return new ReadOnlySequence<byte>(
                first,
                0,
                last,
                last.Memory.Length);
        }

        private sealed class Segment : ReadOnlySequenceSegment<byte>
        {
            public Segment(ReadOnlyMemory<byte> memory)
            {
                Memory = memory;
            }

            public Segment Append(ReadOnlyMemory<byte> memory)
            {
                var next = new Segment(memory)
                {
                    RunningIndex = RunningIndex + Memory.Length
                };

                Next = next;
                return next;
            }
        }
    }

    [Fact]
    public void TryDecode_IncompletePacketDoesNotConsumeInput()
    {
        var output = new ArrayBufferWriter<byte>();

        PacketCodec.Encode(
            new Packet(
                Guid.NewGuid(),
                Protocol.Ping,
                "{}"u8.ToArray()),
            output);

        byte[] encoded = output.WrittenSpan.ToArray();

        // 마지막 1바이트가 아직 도착하지 않은 상황
        var input = new ReadOnlySequence<byte>(
            encoded.AsMemory(0, encoded.Length - 1));

        ReadOnlySequence<byte> original = input;

        bool decoded = PacketCodec.TryDecode(
            ref input,
            out _);

        // 완전한 패킷이 아니므로 해석하지 못해야 함
        Assert.False(decoded);

        // 재수신 후 다시 해석할 수 있도록 입력 위치가 그대로여야 함
        Assert.Equal(original.Start, input.Start);
        Assert.Equal(original.End, input.End);
        Assert.Equal(original.Length, input.Length);
    }

    [Fact]
    public void TryDecode_RejectsInvalidLength()
    {
        // 길이 필드만 있는 잘못된 패킷
        byte[] encoded = new byte[sizeof(int)];

        // 고정 본문은 최소 20바이트여야 하는데 19로 기록
        BinaryPrimitives.WriteInt32BigEndian(
            encoded,
            19);

        var input = new ReadOnlySequence<byte>(encoded);
        ReadOnlySequence<byte> original = input;

        ProtocolException error =
            Assert.Throws<ProtocolException>(() =>
                PacketCodec.TryDecode(ref input, out _));

        Assert.Equal("잘못된 길이", error.Code);

        // 잘못된 패킷도 디코더가 임의로 소비하지 않아야 함
        Assert.Equal(original.Start, input.Start);
        Assert.Equal(original.End, input.End);
    }
}