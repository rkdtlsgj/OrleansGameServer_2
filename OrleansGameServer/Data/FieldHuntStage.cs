using System.Text.Json;
using System.Text.Json.Serialization;

namespace OrleansGameServer.Data;

// FieldMonsterCount는 한 판이 시작될 때 필드에 동시에 등장하는 일반 몬스터 수다.
internal sealed record FieldHuntStage(int Id, string Name, int FieldMonsterId, int FieldMonsterCount, int? BossMonsterId, long GoldReward, long FirstClearElifReward);

internal static class FieldHuntCatalog
{
    private const int LastStageId = 10;
    private static readonly Lazy<IReadOnlyDictionary<int, FieldHuntStage>> _stages = new(() =>
        LoadFromFile(Path.Combine(AppContext.BaseDirectory, "Data", "chapter1-hunt.json")));

    internal static int Count => _stages.Value.Count;
    internal static FieldHuntStage? Find(int id) => _stages.Value.TryGetValue(id, out FieldHuntStage? stage) ? stage : null;

    internal static IReadOnlyDictionary<int, FieldHuntStage> LoadFromFile(string path)
    {
        var options = new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false
        };

        using FileStream stream = File.OpenRead(path);
        FieldHuntStage[]? stages = JsonSerializer.Deserialize<FieldHuntStage[]>(stream, options);

        if (stages is null || stages.Length != LastStageId)
            throw new InvalidDataException("1챕터는 1-1부터 1-10까지 10개 스테이지가 필요합니다.");

        var lookup = new Dictionary<int, FieldHuntStage>();
        foreach (FieldHuntStage stage in stages)
        {
            if (stage is null || stage.Id is < 1 or > LastStageId || string.IsNullOrWhiteSpace(stage.Name))
                throw new InvalidDataException("1챕터 스테이지 번호 또는 이름이 잘못되었습니다.");

            if (stage.FieldMonsterCount is < 10 or > 20)
                throw new InvalidDataException($"1-{stage.Id}의 일반 몬스터 수는 10~20이어야 합니다.");

            if (MonsterCatalog.Find(stage.FieldMonsterId) is null)
                throw new InvalidDataException($"1-{stage.Id}의 일반 몬스터가 등록되지 않았습니다.");

            if ((stage.Id == LastStageId) != stage.BossMonsterId.HasValue)
                throw new InvalidDataException("1-10에만 보스 몬스터를 지정해야 합니다.");

            if (stage.BossMonsterId is int bossId && MonsterCatalog.Find(bossId) is null)
                throw new InvalidDataException($"1-{stage.Id}의 보스 몬스터가 등록되지 않았습니다.");

            if (stage.GoldReward < 0 || stage.FirstClearElifReward < 0)
                throw new InvalidDataException($"1-{stage.Id}의 클리어 보상은 음수일 수 없습니다.");

            if (!lookup.TryAdd(stage.Id, stage))
                throw new InvalidDataException($"1-{stage.Id}가 중복되었습니다.");
        }

        return lookup;
    }
}
