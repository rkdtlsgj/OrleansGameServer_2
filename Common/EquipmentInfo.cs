using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrleansGameServer.Common.Protocol;

[JsonConverter(typeof(JsonStringEnumConverter<EquipmentSlot>))]
public enum EquipmentSlot
{
    Weapon = 1,
    Armor = 2
}

// 같은 종류라도 개별 장비 ID가 다르며, 미장착 상태의 캐릭터 ID는 null이다.
public record EquipmentInfo(Guid EquipmentId, int DefinitionId, string Name, EquipmentSlot Slot,
    long MaxHp, long PhysicalAttack, long MagicAttack, long PhysicalDefense, long MagicDefense, int? EquippedCharacterId)
{
    public int EnhancementLevel { get; init; }
}

public record CharacterEquipmentInfo(int CharacterId, Guid? WeaponEquipmentId, Guid? ArmorEquipmentId, long Version);

public record DungeonEquipmentRewardInfo(int DungeonId, int DefinitionId, string Name);

// 장착 정보는 가방의 현재 페이지에 없는 장비도 포함한다.
public record EquipmentInventoryInfo(EquipmentInfo[] Items, CharacterEquipmentInfo[] Characters,
    Guid? NextEquipmentId, long TotalCount, DungeonEquipmentRewardInfo[] DungeonRewards)
{
    public long EnhancementStones { get; init; }
}

[JsonConverter(typeof(EquipmentActionConverter))]
public enum EquipmentAction
{
    Dismantle = 1,
    Sell = 2,
    Enhance = 3
}

// 기본 enum 변환기는 "Dismantle, Sell"을 1 | 2 = 3(강화)으로 해석할 수 있다.
public sealed class EquipmentActionConverter : JsonConverter<EquipmentAction>
{
    public override EquipmentAction Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("장비 작업 이름이 필요합니다.");

        return reader.GetString() switch
        {
            nameof(EquipmentAction.Dismantle) => EquipmentAction.Dismantle,
            nameof(EquipmentAction.Sell) => EquipmentAction.Sell,
            nameof(EquipmentAction.Enhance) => EquipmentAction.Enhance,
            _ => throw new JsonException("알 수 없는 장비 작업입니다.")
        };
    }

    public override void Write(Utf8JsonWriter writer, EquipmentAction value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

// 확인 창에서 본 강화 단계가 달라졌다면 판매나 분해도 다시 확인해야 한다.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record EquipmentTarget([property: JsonRequired] Guid EquipmentId, [property: JsonRequired] int ExpectedLevel);

public record EquipmentActionInfo(Guid OperationId, EquipmentAction Action, int ItemCount, long GoldDelta, long StoneDelta, int? NewLevel);
