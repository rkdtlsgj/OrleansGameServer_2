using System.Text.Json;
using System.Text.Json.Nodes;
using OrleansGameServer.Data;

namespace OrleansGameServer.Tests.Services;

public class StageCatalogTests
{
    private static StageDefinition CreateStage() => new(1, "초원길", 2001, 2001, 10, 10);

    [Fact]
    public void Find_LoadsPackagedDataAndReturnsNullForUnknownId()
    {
        Assert.Equal(3, StageCatalog.Count);
        Assert.Equal(CreateStage(), StageCatalog.Find(1));
        Assert.Equal(new StageDefinition(2, "숲속길", 2001, 2002, 20, 10), StageCatalog.Find(2));
        Assert.Equal(new StageDefinition(3, "바위길", 2002, 2003, 30, 10), StageCatalog.Find(3));
        Assert.Null(StageCatalog.Find(0));
        Assert.Null(StageCatalog.Find(4));
    }

    [Fact]
    public void BuildLookup_PreservesUnorderedDefinitionsAndZeroRewards()
    {
        StageDefinition first = CreateStage() with { GoldReward = 0, FirstClearElifReward = 0 };
        StageDefinition second = new(2, "숲속길", 2001, 2002, 20, 10);

        Dictionary<int, StageDefinition> lookup = StageCatalog.BuildLookup([second, first]);

        Assert.Equal(2, lookup.Count);
        Assert.Equal(first, lookup[1]);
        Assert.Equal(second, lookup[2]);
    }

    [Fact]
    public void BuildLookup_RejectsNullCollection() => Assert.Throws<ArgumentNullException>(() => StageCatalog.BuildLookup(null!));

    [Fact]
    public void BuildLookup_RejectsNullEntry() => Assert.Throws<ArgumentException>(() => StageCatalog.BuildLookup([null!]));

    [Fact]
    public void BuildLookup_RejectsEmptyData() => Assert.Throws<InvalidDataException>(() => StageCatalog.BuildLookup([]));

    [Fact]
    public void BuildLookup_RejectsDuplicateIds() => Assert.Throws<ArgumentException>(() => StageCatalog.BuildLookup([CreateStage(), CreateStage()]));

    [Theory]
    [InlineData(2, 3)]
    [InlineData(1, 3)]
    public void BuildLookup_RejectsIdsThatAreNotConsecutiveFromOne(int firstId, int secondId)
    {
        StageDefinition first = CreateStage() with { Id = firstId };
        StageDefinition second = CreateStage() with { Id = secondId };

        Assert.Throws<ArgumentException>(() => StageCatalog.BuildLookup([first, second]));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("name")]
    [InlineData("fieldMonster")]
    [InlineData("bossMonster")]
    [InlineData("gold")]
    [InlineData("elif")]
    public void BuildLookup_RejectsInvalidDefinitions(string field)
    {
        StageDefinition valid = CreateStage();
        StageDefinition invalid = field switch
        {
            "id" => valid with { Id = 0 },
            "name" => valid with { Name = " " },
            "fieldMonster" => valid with { FieldMonsterId = 9999 },
            "bossMonster" => valid with { BossMonsterId = 9999 },
            "gold" => valid with { GoldReward = -1 },
            "elif" => valid with { FirstClearElifReward = -1 },
            _ => throw new ArgumentException("알 수 없는 테스트 필드입니다.", nameof(field))
        };

        Assert.Throws<ArgumentException>(() => StageCatalog.BuildLookup([invalid]));
    }

    [Fact]
    public void LoadFromFile_PreservesLongMaxValueRewards()
    {
        StageDefinition expected = CreateStage() with { GoldReward = long.MaxValue, FirstClearElifReward = long.MaxValue };
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { expected }));
            Assert.Equal(expected, StageCatalog.LoadFromFile(path)[1]);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    public void LoadFromFile_RejectsEmptyData(string json)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            Assert.Throws<InvalidDataException>(() => StageCatalog.LoadFromFile(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""[{"Id":1,"Name":"초원길","FieldMonsterId":2001,"BossMonsterId":2001,"GoldReward":10,"FirstClearElifReward":10,"Unknown":1}]""")]
    [InlineData("""[{"Id":1,"Name":"초원길","MonsterId":2001,"GoldReward":10,"FirstClearElifReward":10}]""")]
    [InlineData("""[{"Id":1,"Name":"초원길","FieldMonsterId":2001,"BossMonsterId":2001,"GoldReward":10,"FirstClearElifReward":10,"MonsterId":2001}]""")]
    public void LoadFromFile_RejectsInvalidJsonSchema(string json)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            Assert.Throws<JsonException>(() => StageCatalog.LoadFromFile(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LoadFromFile_RequiresEveryField()
    {
        string path = Path.GetTempFileName();
        try
        {
            foreach (string field in new[] { "Id", "Name", "FieldMonsterId", "BossMonsterId", "GoldReward", "FirstClearElifReward" })
            {
                JsonObject stage = JsonSerializer.SerializeToNode(CreateStage())!.AsObject();
                stage.Remove(field);
                File.WriteAllText(path, new JsonArray(stage).ToJsonString());
                Assert.Throws<JsonException>(() => StageCatalog.LoadFromFile(path));
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LoadFromFile_RejectsNullEntry()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[null]");
            Assert.Throws<ArgumentException>(() => StageCatalog.LoadFromFile(path));
        }
        finally { File.Delete(path); }
    }
}
