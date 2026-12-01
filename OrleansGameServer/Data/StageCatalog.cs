using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrleansGameServer.Data;

// 일반 사냥과 보스 도전에서 각각 사용할 몬스터와 클리어 보상을 정의한다.
internal sealed record StageDefinition(int Id, string Name, int FieldMonsterId, int BossMonsterId, long GoldReward, long FirstClearElifReward);
internal static class StageCatalog
{
    private static readonly Dictionary<int, StageDefinition> _stages = LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Data", "stages.json"));

    internal static int Count => _stages.Count;

    // 등록되지 않은 스테이지 번호는 null을 반환한다.
    internal static StageDefinition? Find(int id) => _stages.TryGetValue(id, out StageDefinition? stage) ? stage : null;

    // JSON 파일을 읽는다. 누락된 필드나 오타가 난 필드를 기본값으로 넘기지 않는다.
    internal static Dictionary<int, StageDefinition> LoadFromFile(string path)
    {
        var options = new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        using FileStream stream = File.OpenRead(path);
        StageDefinition[]? definitions = JsonSerializer.Deserialize<StageDefinition[]>(stream, options);

        if (definitions is null) 
            throw new InvalidDataException("스테이지 데이터가 비어 있습니다.");

        return BuildLookup(definitions);
    }

    // 번호·몬스터·보상을 검증하고 스테이지 번호로 찾을 수 있게 만든다.
    internal static Dictionary<int, StageDefinition> BuildLookup(IEnumerable<StageDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var lookup = new Dictionary<int, StageDefinition>();

        foreach (StageDefinition stage in definitions)
        {
            if (stage is null)
                throw new ArgumentException("스테이지 정보가 null입니다.", nameof(definitions));

            if (stage.Id <= 0 || string.IsNullOrWhiteSpace(stage.Name)) 
                throw new ArgumentException("스테이지 번호 또는 이름이 잘못되었습니다.", nameof(definitions));

            if (MonsterCatalog.Find(stage.FieldMonsterId) is null)
                throw new ArgumentException($"스테이지 {stage.Id}의 일반 몬스터 {stage.FieldMonsterId}가 등록되지 않았습니다.", nameof(definitions));

            if (MonsterCatalog.Find(stage.BossMonsterId) is null)
                throw new ArgumentException($"스테이지 {stage.Id}의 보스 몬스터 {stage.BossMonsterId}가 등록되지 않았습니다.", nameof(definitions));

            if (stage.GoldReward < 0 || stage.FirstClearElifReward < 0) 
                throw new ArgumentException("스테이지 보상은 음수일 수 없습니다.", nameof(definitions));

            lookup.Add(stage.Id, stage);
        }

        if (lookup.Count == 0) 
            throw new InvalidDataException("스테이지 데이터가 비어 있습니다.");

        // 다음 번호로 진행할 수 있도록 1부터 빠진 번호가 없는지 확인한다.
        for (int id = 1; id <= lookup.Count; id++)
            if (!lookup.ContainsKey(id)) 
                throw new ArgumentException("스테이지 번호는 1부터 연속이어야 합니다.", nameof(definitions));

        return lookup;
    }
}
