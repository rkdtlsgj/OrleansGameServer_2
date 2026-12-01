using System.Text.Json.Serialization;

namespace OrleansGameServer.Common.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter<RewardType>))]
public enum RewardType
{
    Gold = 1,
    Elif = 2,
    StarCandy = 3,
    DungeonTicket = 4,
    DrawPoints = 5,
    Character = 6,
    CharacterShard = 7
}

// 지급·환불 수량은 양수이며, 캐릭터·조각에만 CharacterId를 지정한다. 현재 잔액과는 별개다.
public record RewardItem(RewardType Type, long Amount, int? CharacterId = null);
