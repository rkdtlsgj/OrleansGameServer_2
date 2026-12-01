using System.Buffers;
using OrleansGameServer.Common.Protocol;
using OrleansGameServer.Networking;

namespace OrleansGameServer.Tests.Networking;

public sealed class RequestMaterializerTests
{
    [Fact]
    public void Materialize_RoutesGetFormation()
    {
        Guid id = Guid.NewGuid();
        var packet = new PacketView(id, Protocol.GetFormation, new ReadOnlySequence<byte>("{}"u8.ToArray()));
        var request = Assert.IsType<OwnedRequest<GetFormationRequest>>(RequestMaterializer.Materialize(packet));

        Assert.Equal(id, request.Id);
        Assert.Equal(Protocol.GetFormation, request.Protocol);
    }

    [Theory]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":null,"SubCharacter2Id":1003,"ExpectedVersion":9223372036854775807}""", null, 1003)]
    [InlineData("""{"MainCharacterId":1001,"SubCharacter1Id":1002,"SubCharacter2Id":null,"ExpectedVersion":9223372036854775807}""", 1002, null)]
    public void Materialize_RoutesFormationWithOwnedValues(string json, int? sub1Id, int? sub2Id)
    {
        Guid id = Guid.NewGuid();
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
        var packet = new PacketView(id, Protocol.SetFormation, new ReadOnlySequence<byte>(bytes));
        var request = Assert.IsType<OwnedRequest<SetFormationRequest>>(RequestMaterializer.Materialize(packet));

        bytes.AsSpan().Clear();
        Assert.Equal(id, request.Id);
        Assert.Equal(Protocol.SetFormation, request.Protocol);
        Assert.Equal(new SetFormationRequest(1001, sub1Id, sub2Id, long.MaxValue), request.Payload);
    }

    [Theory]
    [InlineData(Protocol.GetFormation, """{"AccountId":"00112233-4455-4677-8899-aabbccddeeff"}""")]
    [InlineData(Protocol.SetFormation, """{"MainCharacterId":1001,"SubCharacter1Id":null,"ExpectedVersion":0}""")]
    public void Materialize_RejectsInvalidFormationPayload(Protocol protocol, string json)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(new PacketView(Guid.NewGuid(), protocol, new ReadOnlySequence<byte>(bytes))));
    }

    [Theory]
    [InlineData("01900000-0000-7000-8000-000000000001")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void Materialize_RoutesDrawWithIndependentOperationId(string drawIdText)
    {
        Guid requestId = Guid.NewGuid();
        Guid drawId = Guid.Parse(drawIdText);
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes($$"""{"DrawId":"{{drawIdText}}"}""");
        var packet = new PacketView(requestId, Protocol.DrawCharacter, new ReadOnlySequence<byte>(bytes));

        var request = Assert.IsType<OwnedRequest<DrawCharacterRequest>>(
            RequestMaterializer.Materialize(packet));

        // 수신 버퍼가 바뀌어도 객체화한 요청 값은 유지되어야 한다.
        bytes.AsSpan().Clear();
        Assert.Equal(requestId, request.Id);
        Assert.Equal(Protocol.DrawCharacter, request.Protocol);
        Assert.Equal(drawId, request.Payload.DrawId);
    }

    [Theory]
    [InlineData("01900000-0000-7000-8000-000000000002", 1003)]
    [InlineData("00000000-0000-0000-0000-000000000000", 0)]
    public void Materialize_RoutesExchangeWithOperationIdAndSelection(string exchangeIdText, int characterId)
    {
        Guid requestId = Guid.NewGuid();
        Guid exchangeId = Guid.Parse(exchangeIdText);
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(
            $$"""{"ExchangeId":"{{exchangeIdText}}","CharacterId":{{characterId}}}""");
        var packet = new PacketView(requestId, Protocol.ExchangeCharacter, new ReadOnlySequence<byte>(bytes));

        var request = Assert.IsType<OwnedRequest<ExchangeCharacterRequest>>(
            RequestMaterializer.Materialize(packet));

        bytes.AsSpan().Clear();
        Assert.Equal(requestId, request.Id);
        Assert.Equal(Protocol.ExchangeCharacter, request.Protocol);
        Assert.Equal(exchangeId, request.Payload.ExchangeId);
        Assert.Equal(characterId, request.Payload.CharacterId);
    }

    [Fact]
    public void Materialize_RoutesGetCharacters()
    {
        Guid requestId = Guid.NewGuid();
        var packet = new PacketView(requestId, Protocol.GetCharacters,
            new ReadOnlySequence<byte>("{}"u8.ToArray()));

        var request = Assert.IsType<OwnedRequest<GetCharactersRequest>>(
            RequestMaterializer.Materialize(packet));

        Assert.Equal(requestId, request.Id);
        Assert.Equal(Protocol.GetCharacters, request.Protocol);
        Assert.NotNull(request.Payload);
    }

    [Fact]
    public void Materialize_RoutesUpgradeCharacterStarWithBothArguments()
    {
        Guid requestId = Guid.NewGuid();
        var packet = new PacketView(requestId, Protocol.UpgradeCharacterStar,
            new ReadOnlySequence<byte>("{\"CharacterId\":1002,\"ExpectedCurrentStar\":3}"u8.ToArray()));

        var request = Assert.IsType<OwnedRequest<UpgradeCharacterStarRequest>>(
            RequestMaterializer.Materialize(packet));

        Assert.Equal(requestId, request.Id);
        Assert.Equal(Protocol.UpgradeCharacterStar, request.Protocol);
        Assert.Equal(1002, request.Payload.CharacterId);
        Assert.Equal(3, request.Payload.ExpectedCurrentStar);
    }

    [Theory]
    [InlineData(Protocol.GetCharacters, "{\"AccountId\":\"00112233-4455-4677-8899-aabbccddeeff\"}")]
    [InlineData(Protocol.UpgradeCharacterStar, "{\"CharacterId\":1001}")]
    [InlineData(Protocol.UpgradeCharacterStar, "{\"CharacterId\":1001,\"ExpectedCurrentStar\":1,\"GoldCost\":0}")]
    [InlineData(Protocol.DrawCharacter, "{}")]
    [InlineData(Protocol.DrawCharacter, "{\"DrawId\":\"01900000-0000-7000-8000-000000000001\",\"CharacterId\":1003}")]
    [InlineData(Protocol.DrawCharacter, "{\"DrawId\":\"01900000-0000-7000-8000-000000000001\",\"AccountId\":\"00112233-4455-4677-8899-aabbccddeeff\"}")]
    [InlineData(Protocol.ExchangeCharacter, "{\"ExchangeId\":\"01900000-0000-7000-8000-000000000002\"}")]
    [InlineData(Protocol.ExchangeCharacter, "{\"ExchangeId\":\"01900000-0000-7000-8000-000000000002\",\"CharacterId\":\"1003\"}")]
    [InlineData(Protocol.ExchangeCharacter, "{\"ExchangeId\":\"01900000-0000-7000-8000-000000000002\",\"CharacterId\":1003,\"DrawPointsSpent\":0}")]
    public void Materialize_RejectsInvalidCharacterPayload(Protocol protocol, string json)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);

        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(
            new PacketView(Guid.NewGuid(), protocol, new ReadOnlySequence<byte>(bytes))));
    }

    [Fact]
    public void Materialize_RejectsClientSuppliedAccountId()
    {
        // 입력한 계정 ID를 무시하고 성공하는 대신 잘못된 요청으로 명시적으로 거부한다.
        Assert.Throws<ProtocolException>(() => RequestMaterializer.Materialize(
            new PacketView(Guid.NewGuid(), Protocol.GetPlayer,
                new ReadOnlySequence<byte>("{\"AccountId\":\"00112233-4455-4677-8899-aabbccddeeff\"}"u8.ToArray()))));
    }

    [Fact]
    public void Materialize_AcceptsGetPlayerWithoutAccountId()
    {
        Guid requestId = Guid.NewGuid();
        var packet = new PacketView(requestId, Protocol.GetPlayer,
            new ReadOnlySequence<byte>("{}"u8.ToArray()));

        OwnedRequest request = RequestMaterializer.Materialize(packet);

        Assert.Equal(requestId, request.Id);
        Assert.Equal(Protocol.GetPlayer, request.Protocol);
        Assert.IsType<OwnedRequest<GetPlayerRequest>>(request);
    }
}
