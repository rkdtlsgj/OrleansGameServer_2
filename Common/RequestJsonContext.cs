using System.Text.Json.Serialization;

namespace OrleansGameServer.Common.Protocol;

[JsonSerializable(typeof(PingRequest))]
[JsonSerializable(typeof(RegisterRequest))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(ResumeRequest))]
[JsonSerializable(typeof(LogoutRequest))]
[JsonSerializable(typeof(GetPlayerRequest))]
[JsonSerializable(typeof(GetCharactersRequest))]
[JsonSerializable(typeof(GetEquipmentRequest))]
[JsonSerializable(typeof(SetCharacterEquipmentRequest))]
[JsonSerializable(typeof(ProcessEquipmentRequest))]
[JsonSerializable(typeof(UpgradeCharacterStarRequest))]
[JsonSerializable(typeof(DrawCharacterRequest))]
[JsonSerializable(typeof(ExchangeCharacterRequest))]
[JsonSerializable(typeof(GetFormationRequest))]
[JsonSerializable(typeof(SetFormationRequest))]
[JsonSerializable(typeof(SimulateBattleRequest))]
[JsonSerializable(typeof(GetStagesRequest))]
[JsonSerializable(typeof(BattleStageRequest))]
[JsonSerializable(typeof(EnterDungeonRequest))]
[JsonSerializable(typeof(BattleDungeonRequest))]
[JsonSerializable(typeof(ResolveDungeonRequest))]
[JsonSerializable(typeof(FieldHuntRequest))]
[JsonSerializable(typeof(JoinYachtRequest))]
[JsonSerializable(typeof(GetYachtRequest))]
[JsonSerializable(typeof(CancelYachtRequest))]
[JsonSerializable(typeof(RollYachtRequest))]
[JsonSerializable(typeof(ScoreYachtRequest))]
[JsonSerializable(typeof(LeaveYachtRequest))]

public partial class RequestJsonContext : JsonSerializerContext
{
}
