using System.Text.Json;
using System.Text.Json.Serialization;
using OrleansGameServer.Common.Protocol;

namespace OrleansGameServer.Data;

// 개별 소유 장비는 이 정의를 참조한다. 기준 능력치를 바꾸면 같은 종류의 장비에 함께 반영된다.
internal sealed record EquipmentDefinition(int Id, string Name, EquipmentSlot Slot, long MaxHp, long PhysicalAttack, long MagicAttack, long PhysicalDefense, long MagicDefense);

internal static class EquipmentCatalog
{
    private static readonly Dictionary<int, EquipmentDefinition> _equipment = LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Data", "equipment.json"));

    internal static int Count => _equipment.Count;
    internal static EquipmentDefinition? Find(int id) => _equipment.TryGetValue(id, out EquipmentDefinition? definition) ? definition : null;

    internal static Dictionary<int, EquipmentDefinition> LoadFromFile(string path)
    {
        var options = new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        using FileStream stream = File.OpenRead(path);
        EquipmentDefinition[]? definitions = JsonSerializer.Deserialize<EquipmentDefinition[]>(stream, options);

        if (definitions is null)
            throw new InvalidDataException("장비 데이터가 비어 있습니다.");

        return BuildLookup(definitions);
    }

    internal static Dictionary<int, EquipmentDefinition> BuildLookup(IEnumerable<EquipmentDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var lookup = new Dictionary<int, EquipmentDefinition>();

        foreach (EquipmentDefinition definition in definitions)
        {
            if (definition is null || definition.Id <= 0 || string.IsNullOrWhiteSpace(definition.Name))
                throw new ArgumentException("장비 번호 또는 이름이 잘못되었습니다.", nameof(definitions));

            if (definition.Slot is not (EquipmentSlot.Weapon or EquipmentSlot.Armor))
                throw new ArgumentException("등록되지 않은 장비 슬롯입니다.", nameof(definitions));

            if (definition.MaxHp < 0 || definition.PhysicalAttack < 0 || definition.MagicAttack < 0 || definition.PhysicalDefense < 0 || definition.MagicDefense < 0)
                throw new ArgumentException("장비 능력치는 음수일 수 없습니다.", nameof(definitions));

            lookup.Add(definition.Id, definition);
        }

        if (lookup.Count == 0)
            throw new InvalidDataException("장비 데이터가 비어 있습니다.");

        return lookup;
    }
}
