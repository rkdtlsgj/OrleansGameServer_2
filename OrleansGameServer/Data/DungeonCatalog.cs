using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrleansGameServer.Data;

// 입장 시점의 비용과 보상을 진행 기록에 옮길 때 사용하는 서버 기준값이다.
internal sealed record DungeonDefinition(int Id, string Name, int MonsterId, int MonsterCount, long StarCandyCost, long TicketCost, long GoldReward, long ElifReward)
{
    public int? EquipmentDefinitionId { get; init; }

    internal void Validate()
    {
        if (MonsterCatalog.Find(MonsterId) is null)
            throw new InvalidDataException($"던전 {Id}의 몬스터를 확인하세요.");

        if (MonsterCount is < 2 or > 20)
            throw new InvalidDataException($"던전 {Id}의 몬스터 수는 2~20이어야 합니다.");

        if (Id <= 0 || string.IsNullOrWhiteSpace(Name))
            throw new InvalidDataException("던전 번호와 이름을 확인하세요.");

        if (StarCandyCost < 0 || TicketCost < 0 || GoldReward < 0 || ElifReward < 0)
            throw new InvalidDataException($"던전 {Id}의 비용과 보상은 음수일 수 없습니다.");

        bool usesCandy = StarCandyCost > 0;
        bool usesTicket = TicketCost > 0;

        if (usesCandy == usesTicket)
            throw new InvalidDataException($"던전 {Id}에는 입장 재화 한 종류를 지정하세요.");

        if (GoldReward == 0 && ElifReward == 0)
            throw new InvalidDataException($"던전 {Id}의 클리어 보상을 지정하세요.");

        // 기존 장비 없는 정의는 허용하지만, 지정한 장비는 실제 기준표에 있어야 한다.
        if (EquipmentDefinitionId.HasValue && EquipmentCatalog.Find(EquipmentDefinitionId.Value) is null)
            throw new InvalidDataException($"던전 {Id}의 장비 보상을 확인하세요.");
    }
}

internal static class DungeonCatalog
{
    private static readonly Dictionary<int, DungeonDefinition> _dungeons = LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Data", "dungeons.json"));
    internal static int Count => _dungeons.Count;
    internal static IReadOnlyCollection<DungeonDefinition> All => _dungeons.Values;
    internal static DungeonDefinition? Find(int id) => _dungeons.TryGetValue(id, out DungeonDefinition? dungeon) ? dungeon : null;

    // 필드명을 잘못 써서 비용이나 보상이 0으로 처리되는 것을 막는다.
    internal static Dictionary<int, DungeonDefinition> LoadFromFile(string path)
    {
        var options = new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        using FileStream stream = File.OpenRead(path);
        var definitions = JsonSerializer.Deserialize<DungeonDefinition?[]>(stream, options);

        if (definitions is null || definitions.Length == 0)
            throw new InvalidDataException("던전 목록이 비어 있습니다.");

        var lookup = new Dictionary<int, DungeonDefinition>();

        foreach (DungeonDefinition? dungeon in definitions)
        {
            if (dungeon is null)
                throw new InvalidDataException("던전 정보가 비어 있습니다.");

            dungeon.Validate();

            if (!lookup.TryAdd(dungeon.Id, dungeon))
                throw new InvalidDataException($"던전 번호 {dungeon.Id}가 중복됐습니다.");
        }

        return lookup;
    }
}
