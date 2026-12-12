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
    CharacterShard = 7,
    Equipment = 8
}

// 장비 보상은 수량 1과 정의·개별 ID를 사용한다. 다른 보상은 장비 ID를 지정하지 않는다.
public record RewardItem(RewardType Type, long Amount, int? CharacterId = null,
    int? EquipmentDefinitionId = null, Guid? EquipmentId = null);
