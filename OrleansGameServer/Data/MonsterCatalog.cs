using OrleansGameServer.Common;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrleansGameServer.Data;

internal sealed record MonsterDefinition(int Id, string Name, AttackType AttackType, long MaxHp, long PhysicalAttack, long MagicAttack, long PhysicalDefense, long MagicDefense);

internal static class MonsterCatalog
{
    private static readonly Dictionary<int, MonsterDefinition> _monsters = LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Data", "monsters.json"));

    internal static int Count => _monsters.Count;

    // 등록되지 않은 ID는 null을 반환한다.
    internal static MonsterDefinition? Find(int id) => _monsters.TryGetValue(id, out MonsterDefinition? monster) ? monster : null;

    // 파일을 읽고 필드 누락과 잘못된 정의를 검사한다.
    internal static Dictionary<int, MonsterDefinition> LoadFromFile(string path)
    {
        var options = new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        using FileStream stream = File.OpenRead(path);
        MonsterDefinition[]? definitions = JsonSerializer.Deserialize<MonsterDefinition[]>(stream, options);

        if (definitions is null || definitions.Length == 0)
            throw new InvalidDataException("몬스터 데이터가 비어 있습니다.");

        return BuildLookup(definitions);
    }

    // 검증을 통과한 몬스터를 ID로 조회할 수 있게 만든다.
    internal static Dictionary<int, MonsterDefinition> BuildLookup(IEnumerable<MonsterDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var lookup = new Dictionary<int, MonsterDefinition>();

        foreach (MonsterDefinition monster in definitions)
        {
            if (monster is null)
                throw new ArgumentException("몬스터 정보가 null입니다.", nameof(definitions));

            if (monster.Id <= 0 || string.IsNullOrWhiteSpace(monster.Name))
                throw new ArgumentException("몬스터 ID 또는 이름이 잘못되었습니다.", nameof(definitions));

            if (!Enum.IsDefined(monster.AttackType))
                throw new ArgumentException("공격 유형이 잘못되었습니다.", nameof(definitions));

            if (monster.MaxHp <= 0)
                throw new ArgumentException("최대 체력은 양수여야 합니다.", nameof(definitions));

            if (monster.PhysicalAttack < 0 || monster.MagicAttack < 0 || monster.PhysicalDefense < 0 || monster.MagicDefense < 0)
                throw new ArgumentException("공격력과 방어력은 음수일 수 없습니다.", nameof(definitions));

            if (monster.AttackType == AttackType.Physical && monster.PhysicalAttack == 0)
                throw new ArgumentException("물리 몬스터의 물리 공격력은 양수여야 합니다.", nameof(definitions));

            if (monster.AttackType == AttackType.Magic && monster.MagicAttack == 0)
                throw new ArgumentException("마법 몬스터의 마법 공격력은 양수여야 합니다.", nameof(definitions));

            // Add는 중복 ID를 거부한다.
            lookup.Add(monster.Id, monster);
        }

        return lookup;
    }
}