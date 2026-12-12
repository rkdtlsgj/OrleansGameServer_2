using System.Text.Json.Serialization.Metadata;
using OrleansGameServer.Common.Protocol;



namespace OrleansGameServer.Networking;



internal static class RequestMaterializer
{
    internal static OwnedRequest Materialize(PacketView packet)
    {
        if (packet.Id == Guid.Empty)
            throw new ProtocolException("잘못된 패킷");

        return packet.Protocol switch
        {
            Protocol.Ping => Create(packet, RequestJsonContext.Default.PingRequest),

            Protocol.Register => Create(packet, RequestJsonContext.Default.RegisterRequest),

            Protocol.Login => Create(packet, RequestJsonContext.Default.LoginRequest),

            Protocol.Resume => Create(packet, RequestJsonContext.Default.ResumeRequest),

            Protocol.Logout => Create(packet, RequestJsonContext.Default.LogoutRequest),

            Protocol.GetPlayer => Create(packet, RequestJsonContext.Default.GetPlayerRequest),

            Protocol.GetCharacters => Create(packet, RequestJsonContext.Default.GetCharactersRequest),

            Protocol.GetEquipment => Create(packet, RequestJsonContext.Default.GetEquipmentRequest),

            Protocol.SetCharacterEquipment => Create(packet, RequestJsonContext.Default.SetCharacterEquipmentRequest),

            Protocol.ProcessEquipment => Create(packet, RequestJsonContext.Default.ProcessEquipmentRequest),

            Protocol.UpgradeCharacterStar => Create(packet, RequestJsonContext.Default.UpgradeCharacterStarRequest),

            Protocol.DrawCharacter => Create(packet, RequestJsonContext.Default.DrawCharacterRequest),

            Protocol.ExchangeCharacter => Create(packet, RequestJsonContext.Default.ExchangeCharacterRequest),

            Protocol.GetFormation => Create(packet, RequestJsonContext.Default.GetFormationRequest),

            Protocol.SetFormation => Create(packet, RequestJsonContext.Default.SetFormationRequest),
            
            Protocol.SimulateBattle => Create(packet, RequestJsonContext.Default.SimulateBattleRequest),

            Protocol.GetStages => Create(packet, RequestJsonContext.Default.GetStagesRequest),

            Protocol.BattleStage => Create(packet, RequestJsonContext.Default.BattleStageRequest),

            Protocol.FieldHunt => Create(packet, RequestJsonContext.Default.FieldHuntRequest),

            Protocol.EnterDungeon => Create(packet, RequestJsonContext.Default.EnterDungeonRequest),

            Protocol.BattleDungeon => Create(packet, RequestJsonContext.Default.BattleDungeonRequest),

            Protocol.ResolveDungeon => Create(packet, RequestJsonContext.Default.ResolveDungeonRequest),

            Protocol.JoinYacht => Create(packet, RequestJsonContext.Default.JoinYachtRequest),

            Protocol.GetYacht => Create(packet, RequestJsonContext.Default.GetYachtRequest),

            Protocol.CancelYacht => Create(packet, RequestJsonContext.Default.CancelYachtRequest),

            Protocol.RollYacht => Create(packet, RequestJsonContext.Default.RollYachtRequest),

            Protocol.ScoreYacht => Create(packet, RequestJsonContext.Default.ScoreYachtRequest),

            Protocol.LeaveYacht => Create(packet, RequestJsonContext.Default.LeaveYachtRequest),

            _ => throw new ProtocolException("지원하지않는 protocol")
        };

      
    }


    private static OwnedRequest<TRequest> Create<TRequest>(PacketView packet, JsonTypeInfo<TRequest> jsonTypeInfo) where TRequest : Common.Protocol.IRequest
    {
        TRequest payload = PacketReader.Deserialize(packet, jsonTypeInfo);

        return new OwnedRequest<TRequest>(packet.Id, packet.Protocol, payload);
    }
}
