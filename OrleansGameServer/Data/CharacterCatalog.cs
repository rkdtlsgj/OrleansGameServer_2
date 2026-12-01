using OrleansGameServer.Common;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrleansGameServer.Data;

internal static class CharacterCatalog
{
    private static readonly Dictionary<int, CharacterDefinition> _characters = LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Data", "characters.json"));

    // 시작 시 이 값을 읽어 파일 로딩과 검증을 완료하고 등록 개수를 확인한다.
    internal static int Count => _characters.Count;

    internal static CharacterDefinition? Find(int id)
    {
        return _characters.TryGetValue(id, out CharacterDefinition? character) ? character : null;
    }

    internal static Dictionary<int, CharacterDefinition> LoadFromFile(string path)
    {
        var options = new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        using FileStream stream = File.OpenRead(path);
        CharacterDefinition[]? definitions = JsonSerializer.Deserialize<CharacterDefinition[]>(stream, options);

        if (definitions is null || definitions.Length == 0)
            throw new InvalidDataException("캐릭터 데이터가 비어 있습니다.");

        return BuildLookup(definitions);
    }

    internal static Dictionary<int, CharacterDefinition> BuildLookup(IEnumerable<CharacterDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        var lookup = new Dictionary<int, CharacterDefinition>();

        //각종 오류 처리
        foreach (CharacterDefinition character in definitions)
        {
            if (character is null)
                throw new ArgumentException("캐릭터 정보가 null입니다.", nameof(definitions));

            if (character.Id <= 0)
                throw new ArgumentException("캐릭터 ID는 양수여야 합니다.", nameof(definitions));

            if (string.IsNullOrWhiteSpace(character.Name))
                throw new ArgumentException("캐릭터 이름이 비어 있습니다.", nameof(definitions));

            if (character.BaseStar < 1 || character.BaseStar > 3)
                throw new ArgumentException("기본 성급은 1~3이어야 합니다.", nameof(definitions));

            if (!Enum.IsDefined(character.AttackType) || !Enum.IsDefined(character.Position))
                throw new ArgumentException("공격 유형 또는 배치가 잘못되었습니다.", nameof(definitions));

            if (character.MaxHp <= 0)
                throw new ArgumentException("최대 체력은 양수여야 합니다.", nameof(definitions));

            if (character.PhysicalAttack < 0 || character.MagicAttack < 0 ||
                character.PhysicalDefense < 0 || character.MagicDefense < 0)
                throw new ArgumentException("공격력과 방어력은 음수일 수 없습니다.", nameof(definitions));

            if (character.AttackType == AttackType.Physical && character.PhysicalAttack == 0)
                throw new ArgumentException("물리 캐릭터의 물리 공격력은 양수여야 합니다.", nameof(definitions));

            if (character.AttackType == AttackType.Magic && character.MagicAttack == 0)
                throw new ArgumentException("마법 캐릭터의 마법 공격력은 양수여야 합니다.", nameof(definitions));

            // Add는 같은 ID가 이미 있으면 예외를 던져 중복 등록을 막는다.
            lookup.Add(character.Id, character);
        }

        return lookup;
    }
}
