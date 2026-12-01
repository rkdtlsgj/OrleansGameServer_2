using System.Text.Json;
using OrleansGameServer.Common;
using OrleansGameServer.Data;

namespace OrleansGameServer.Tests.Services;

public class BattleCatalogTests
{
    private static MonsterDefinition CreateMonster() => new(2001, "훈련 슬라임", AttackType.Physical, 120, 15, 0, 5, 2);

    [Fact]
    public void Find_LoadsPackagedDataAndReturnsNullForUnknownId()
    {
        Assert.Equal(3, MonsterCatalog.Count);
        Assert.Equal(CreateMonster(), MonsterCatalog.Find(2001));
        Assert.Equal(new MonsterDefinition(2002, "훈련 위습", AttackType.Magic, 160, 0, 24, 8, 5), MonsterCatalog.Find(2002));
        Assert.Equal(new MonsterDefinition(2003, "훈련 골렘", AttackType.Physical, 500, 45, 0, 25, 20), MonsterCatalog.Find(2003));
        Assert.Null(MonsterCatalog.Find(9999));
    }

    [Fact]
    public void BuildLookup_PreservesDefinitionsById()
    {
        MonsterDefinition first = CreateMonster();
        MonsterDefinition second = first with { Id = 2002, MaxHp = 3000000000L };

        Dictionary<int, MonsterDefinition> lookup = MonsterCatalog.BuildLookup([first, second]);

        Assert.Equal(2, lookup.Count);
        Assert.Equal(first, lookup[2001]);
        Assert.Equal(second, lookup[2002]);
    }

    [Fact]
    public void BuildLookup_RejectsNullCollection() => Assert.Throws<ArgumentNullException>(() => MonsterCatalog.BuildLookup(null!));

    [Fact]
    public void BuildLookup_RejectsNullEntry() => Assert.Throws<ArgumentException>(() => MonsterCatalog.BuildLookup([null!]));

    [Fact]
    public void BuildLookup_RejectsDuplicateIds() => Assert.Throws<ArgumentException>(() => MonsterCatalog.BuildLookup([CreateMonster(), CreateMonster()]));

    [Theory]
    [InlineData("id")]
    [InlineData("name")]
    [InlineData("type")]
    [InlineData("hp")]
    [InlineData("pa")]
    [InlineData("ma")]
    [InlineData("pd")]
    [InlineData("md")]
    [InlineData("physicalZero")]
    [InlineData("magicZero")]
    public void BuildLookup_RejectsInvalidDefinitions(string field)
    {
        MonsterDefinition valid = CreateMonster();
        MonsterDefinition invalid = field switch
        {
            "id" => valid with { Id = 0 },
            "name" => valid with { Name = " " },
            "type" => valid with { AttackType = (AttackType)3 },
            "hp" => valid with { MaxHp = 0 },
            "pa" => valid with { PhysicalAttack = -1 },
            "ma" => valid with { MagicAttack = -1 },
            "pd" => valid with { PhysicalDefense = -1 },
            "md" => valid with { MagicDefense = -1 },
            "physicalZero" => valid with { PhysicalAttack = 0 },
            "magicZero" => valid with { AttackType = AttackType.Magic, MagicAttack = 0 },
            _ => throw new ArgumentException("알 수 없는 테스트 필드입니다.", nameof(field))
        };

        Assert.Throws<ArgumentException>(() => MonsterCatalog.BuildLookup([invalid]));
    }

    [Fact]
    public void LoadFromFile_PreservesLongStats()
    {
        MonsterDefinition expected = CreateMonster() with { MaxHp = long.MaxValue, PhysicalAttack = 3000000000L };
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { expected }));
            Assert.Equal(expected, MonsterCatalog.LoadFromFile(path)[expected.Id]);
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
            Assert.Throws<InvalidDataException>(() => MonsterCatalog.LoadFromFile(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("[{}]")]
    [InlineData("{")]
    [InlineData("""[{"Id":2001,"Name":"슬라임","AttackType":1,"MaxHp":120,"PhysicalAttack":15,"MagicAttack":0,"PhysicalDefense":5,"MagicDefense":2,"GoldReward":10}]""")]
    public void LoadFromFile_RejectsInvalidJsonSchema(string json)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            Assert.Throws<JsonException>(() => MonsterCatalog.LoadFromFile(path));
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
            Assert.Throws<ArgumentException>(() => MonsterCatalog.LoadFromFile(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LoadFromFile_DoesNotHideMissingFile()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        Assert.Throws<FileNotFoundException>(() => MonsterCatalog.LoadFromFile(path));
    }
}
