using System.Text.Json;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Tests.Networking;

public class HuntControlContractTests
{
    [Fact]
    public void SourceGeneratedRequests_RoundTripControlsAndAcceptOldRequests()
    {
        var control = new HuntControlInfo(123, -1, false, true, false);
        var field = new FieldHuntRequest(Guid.NewGuid(), 2, FieldHuntAction.Poll) { Control = control };
        var dungeon = new BattleDungeonRequest(Guid.NewGuid()) { Control = control };
        Assert.Equal(field, JsonSerializer.Deserialize(JsonSerializer.Serialize(field, RequestJsonContext.Default.FieldHuntRequest), RequestJsonContext.Default.FieldHuntRequest));
        Assert.Equal(dungeon, JsonSerializer.Deserialize(JsonSerializer.Serialize(dungeon, RequestJsonContext.Default.BattleDungeonRequest), RequestJsonContext.Default.BattleDungeonRequest));
        string old = "{\"RunId\":\"" + Guid.NewGuid() + "\"}";
        Assert.Null(JsonSerializer.Deserialize(old, RequestJsonContext.Default.BattleDungeonRequest)!.Control);
    }

    [Theory]
    [InlineData("{\"Sequence\":1,\"Horizontal\":0,\"Jump\":false,\"DropThrough\":false}")]
    [InlineData("{\"Sequence\":1,\"Horizontal\":0,\"Jump\":false,\"DropThrough\":false,\"AutoHunt\":false,\"PlayerHp\":999}")]
    public void Control_RejectsMissingOrUnrecognizedFields(string control)
    {
        string json = "{\"RunId\":\"" + Guid.NewGuid() + "\",\"Control\":" + control + "}";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, RequestJsonContext.Default.BattleDungeonRequest));
    }
}
