using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.LoadTests;

namespace OrleansGameServer.Tests.Performance;

public sealed class LoadConnectionTests
{
    [Fact]
    public async Task Request_ReadsFragmentedPacketAndRecordsOneSample()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task server = ReplyAsync(listener, async (stream, packet) =>
        {
            byte[] reply = Encode(packet.Id, packet.Protocol, "{\"Ok\":true,\"ErrorCode\":\"None\",\"Data\":\"pong\"}");
            await stream.WriteAsync(reply.AsMemory(0, 2));
            await Task.Delay(20);
            await stream.WriteAsync(reply.AsMemory(2, 11));
            await Task.Delay(20);
            await stream.WriteAsync(reply.AsMemory(13));
        });
        await using LoadConnection connection = await LoadConnection.ConnectAsync(Port(listener), CancellationToken.None);
        List<RequestSample> samples = [];
        connection.Observe = samples.Add;

        string result = await connection.RequestAsync<string>(Protocol.Ping, new PingRequest(), CancellationToken.None);

        Assert.Equal("pong", result);
        RequestSample sample = Assert.Single(samples);
        Assert.Equal("Ping", sample.Operation);
        Assert.True(sample.Success);
        Assert.Null(sample.Failure);
        Assert.True(sample.Milliseconds >= 0);
        Assert.True(sample.StartedTimestamp > 0);
        await server;
    }

    [Theory]
    [InlineData(true, "RequestIdMismatch")]
    [InlineData(false, "ProtocolMismatch")]
    public async Task Request_RejectsWrongCorrelation(bool wrongId, string expectedFailure)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task server = ReplyAsync(listener, (stream, packet) => stream.WriteAsync(Encode(
            wrongId ? Guid.NewGuid() : packet.Id,
            wrongId ? packet.Protocol : Protocol.GetPlayer,
            "{\"Ok\":true,\"ErrorCode\":\"None\",\"Data\":\"pong\"}")).AsTask());
        await using LoadConnection connection = await LoadConnection.ConnectAsync(Port(listener), CancellationToken.None);
        List<RequestSample> samples = [];
        connection.Observe = samples.Add;

        LoadRequestException error = await Assert.ThrowsAsync<LoadRequestException>(() =>
            connection.RequestAsync<string>(Protocol.Ping, new PingRequest(), CancellationToken.None));

        Assert.Equal(expectedFailure, error.FailureCode);
        Assert.False(Assert.Single(samples).Success);
        Assert.Equal(expectedFailure, samples[0].Failure);
        await server;
    }

    [Theory]
    [InlineData("{\"Ok\":false,\"ErrorCode\":\"NotAuthenticated\",\"Data\":\"secret-value\"}", "ServerError:NotAuthenticated")]
    [InlineData("{\"Ok\":true,\"ErrorCode\":\"NotAuthenticated\",\"Data\":\"secret-value\"}", "InvalidResponse")]
    [InlineData("{\"Ok\":false,\"ErrorCode\":\"secret-value\",\"Data\":null}", "InvalidResponse")]
    [InlineData("{\"Ok\":true,\"ErrorCode\":\"None\"}", "InvalidResponse")]
    public async Task Request_RejectsErrorsWithoutIncludingResponseContent(string json, string expectedFailure)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task server = ReplyAsync(listener, (stream, packet) => stream.WriteAsync(Encode(packet.Id, packet.Protocol, json)).AsTask());
        await using LoadConnection connection = await LoadConnection.ConnectAsync(Port(listener), CancellationToken.None);
        List<RequestSample> samples = [];
        connection.Observe = samples.Add;

        LoadRequestException error = await Assert.ThrowsAsync<LoadRequestException>(() =>
            connection.RequestAsync<string>(Protocol.Ping, new PingRequest(), CancellationToken.None));

        Assert.Equal(expectedFailure, error.FailureCode);
        Assert.DoesNotContain("secret-value", error.ToString());
        Assert.Equal(expectedFailure, Assert.Single(samples).Failure);
        await server;
    }

    [Fact]
    public async Task Request_RecordsTimeoutAndDoesNotReuseUncertainConnection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task server = ReplyAsync(listener, async (stream, _) =>
        {
            byte[] probe = new byte[1];
            Assert.Equal(0, await stream.ReadAsync(probe).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        });
        await using LoadConnection connection = await LoadConnection.ConnectAsync(Port(listener), CancellationToken.None);
        List<RequestSample> samples = [];
        connection.Observe = samples.Add;

        LoadRequestException error = await Assert.ThrowsAsync<LoadRequestException>(() =>
            connection.RequestAsync<string>(Protocol.Ping, new PingRequest(), CancellationToken.None));

        Assert.Equal("Timeout", error.FailureCode);
        Assert.Equal("Timeout", Assert.Single(samples).Failure);
        Assert.True(samples[0].Milliseconds >= 4500);
        LoadRequestException retry = await Assert.ThrowsAsync<LoadRequestException>(() =>
            connection.RequestAsync<string>(Protocol.Ping, new PingRequest(), CancellationToken.None));
        Assert.Equal("ConnectionUnavailable", retry.FailureCode);
        Assert.Single(samples);
        await server;
    }

    [Fact]
    public async Task Request_RecordsClosedConnection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task server = ReplyAsync(listener, (_, _) => Task.CompletedTask);
        await using LoadConnection connection = await LoadConnection.ConnectAsync(Port(listener), CancellationToken.None);
        List<RequestSample> samples = [];
        connection.Observe = samples.Add;

        LoadRequestException error = await Assert.ThrowsAsync<LoadRequestException>(() =>
            connection.RequestAsync<string>(Protocol.Ping, new PingRequest(), CancellationToken.None));

        Assert.Equal("ConnectionClosed", error.FailureCode);
        Assert.Equal("ConnectionClosed", Assert.Single(samples).Failure);
        await server;
    }

    [Fact]
    public async Task Request_RejectsOversizedLengthBeforeReadingBody()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task server = ReplyAsync(listener, async (stream, _) =>
        {
            byte[] prefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix, int.MaxValue);
            await stream.WriteAsync(prefix);
        });
        await using LoadConnection connection = await LoadConnection.ConnectAsync(Port(listener), CancellationToken.None);

        LoadRequestException error = await Assert.ThrowsAsync<LoadRequestException>(() =>
            connection.RequestAsync<string>(Protocol.Ping, new PingRequest(), CancellationToken.None));

        Assert.Equal("InvalidPacket", error.FailureCode);
        await server;
    }

    [Fact]
    public void SameClear_ComparesRewardAmountsInsteadOfArrayReferences()
    {
        Guid hunt = Guid.NewGuid();
        var first = new FieldHuntClearInfo(hunt, 1, 1, true, [new(RewardType.Gold, 10), new(RewardType.Elif, 10)]);
        var repeated = new FieldHuntClearInfo(hunt, 1, 1, true, [new(RewardType.Gold, 10), new(RewardType.Elif, 10)]);
        var changed = repeated with { Rewards = [new(RewardType.Gold, 20), new(RewardType.Elif, 10)] };

        Assert.True(LoadWorkloads.SameClear(first, repeated));
        Assert.False(LoadWorkloads.SameClear(first, changed));
    }

    private static int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    private static async Task ReplyAsync(TcpListener listener, Func<NetworkStream, Packet, Task> reply)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        byte[] prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix);
        byte[] bytes = new byte[4 + BinaryPrimitives.ReadInt32BigEndian(prefix)];
        prefix.CopyTo(bytes, 0);
        await stream.ReadExactlyAsync(bytes.AsMemory(4));
        Packet packet = Decode(bytes);
        await reply(stream, packet);
    }

    private static Packet Decode(byte[] bytes)
    {
        var input = new ReadOnlySequence<byte>(bytes);
        Assert.True(PacketCodec.TryDecode(ref input, out PacketView packet));
        return new(packet.Id, packet.Protocol, packet.Payload.ToArray());
    }

    private static byte[] Encode(Guid id, Protocol protocol, string json)
    {
        var buffer = new ArrayBufferWriter<byte>();
        PacketCodec.Encode(new(id, protocol, Encoding.UTF8.GetBytes(json)), buffer);
        return buffer.WrittenSpan.ToArray();
    }
}
