namespace OrleansGameServer.Common.Protocol;

using System.Text.Json.Serialization;

public interface IRequest { }



public record PingRequest() : IRequest; //핑

public record RegisterRequest(string UserName, string Password) : IRequest; // 생성

public record LoginRequest(string UserName, string Password) : IRequest; // 로그인

public record ResumeRequest(string SessionToken) : IRequest; // 세션 복구

public record LogoutRequest(string SessionToken) : IRequest;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public record GetPlayerRequest() : IRequest; //조회

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GetCharactersRequest() : IRequest; // 보유캐릭터 조회

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GetEquipmentRequest([property: JsonRequired] Guid? AfterEquipmentId) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record SetCharacterEquipmentRequest([property: JsonRequired] int CharacterId, [property: JsonRequired] Guid? WeaponEquipmentId,
    [property: JsonRequired] Guid? ArmorEquipmentId, [property: JsonRequired] long ExpectedVersion) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ProcessEquipmentRequest([property: JsonRequired] Guid OperationId, [property: JsonRequired] EquipmentAction Action,
    [property: JsonRequired] EquipmentTarget[] Targets) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record UpgradeCharacterStarRequest([property: JsonRequired] int CharacterId, [property: JsonRequired] int ExpectedCurrentStar) : IRequest; //등급 업

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record DrawCharacterRequest([property: JsonRequired] Guid DrawId) : IRequest; // 뽑기

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ExchangeCharacterRequest([property: JsonRequired] Guid ExchangeId, [property: JsonRequired] int CharacterId) : IRequest; // 교환

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GetFormationRequest() : IRequest; // 편성 조회

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record SetFormationRequest([property: JsonRequired] int MainCharacterId, [property: JsonRequired] int? SubCharacter1Id, [property: JsonRequired] int? SubCharacter2Id, [property: JsonRequired] long ExpectedVersion) : IRequest; // 편성 저장

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record SimulateBattleRequest([property: JsonRequired] int MonsterId) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GetStagesRequest() : IRequest; // 진행도와 스테이지 목록 조회

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record BattleStageRequest([property: JsonRequired] Guid OperationId, [property: JsonRequired] int StageId) : IRequest; // 같은 전투 재시도는 작업 ID 유지

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record EnterDungeonRequest([property: JsonRequired] Guid RunId, [property: JsonRequired] int DungeonId) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record BattleDungeonRequest([property: JsonRequired] Guid RunId) : IRequest
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HuntControlInfo? Control { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ResolveDungeonRequest([property: JsonRequired] Guid RunId, [property: JsonRequired] int DungeonId) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record FieldHuntRequest([property: JsonRequired] Guid HuntId, [property: JsonRequired] int AttemptNumber, [property: JsonRequired] FieldHuntAction Action) : IRequest
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HuntControlInfo? Control { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record JoinYachtRequest() : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record GetYachtRequest() : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record CancelYachtRequest([property: JsonRequired] Guid TicketId) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record RollYachtRequest([property: JsonRequired] Guid RoomId, [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] int HeldDiceMask) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record ScoreYachtRequest([property: JsonRequired] Guid RoomId, [property: JsonRequired] long ExpectedVersion, [property: JsonRequired] YachtScoreCategory Category) : IRequest;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record LeaveYachtRequest([property: JsonRequired] Guid RoomId) : IRequest;

