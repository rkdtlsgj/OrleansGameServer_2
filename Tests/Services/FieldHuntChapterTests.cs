using System.Text.Json;
using System.Text.Json.Nodes;
using OrleansGameServer.Data;
using OrleansGameServer.Services;

namespace OrleansGameServer.Tests.Services;

public class FieldHuntChapterTests
{
    [Fact]
    public void AllTenStages_StartWithTheConfiguredPopulationTogether()
    {
        int[] counts = [10, 11, 12, 13, 14, 15, 16, 17, 18, 20];
        Assert.Equal(counts.Length, FieldHuntCatalog.Count);

        for (int id = 1; id <= counts.Length; id++)
        {
            var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(id));
            var attempt = new FieldHuntAttempt(stage);
            Assert.Equal(counts[id - 1], attempt.RemainingFieldMonsters);
            Assert.All(Enumerable.Range(1, counts[id - 1]), slot => Assert.True(attempt.IsAlive(slot)));
            Assert.Equal(id == 10, stage.BossMonsterId.HasValue);
            Assert.False(attempt.IsAlive(stage.FieldMonsterCount + 1));
        }

        Assert.Null(FieldHuntCatalog.Find(11));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public void NormalStage_AdvancesOnlyAfterEveryDistinctMonsterDies(int stageId)
    {
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(stageId));
        var attempt = new FieldHuntAttempt(stage);
        Assert.False(attempt.ReportDefeat(stage.FieldMonsterCount + 1));

        foreach (int slot in Enumerable.Range(1, stage.FieldMonsterCount - 1))
        {
            Assert.True(attempt.ReportDefeat(slot));
            Assert.False(attempt.ReportDefeat(slot));
        }

        Assert.False(attempt.IsCleared);
        Assert.Throws<InvalidOperationException>(() => attempt.NextStageId(FieldHuntCatalog.Count));
        Assert.True(attempt.ReportDefeat(stage.FieldMonsterCount));
        Assert.True(attempt.IsCleared);
        Assert.False(attempt.Fail());
        Assert.Equal(stageId + 1, attempt.NextStageId(FieldHuntCatalog.Count));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(10, false)]
    [InlineData(10, true)]
    public void Failure_RetriesSameStageWithAFreshPopulation(int id, bool atBoss)
    {
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(id));
        var attempt = new FieldHuntAttempt(stage);
        int kills = atBoss ? stage.FieldMonsterCount : 1;

        foreach (int slot in Enumerable.Range(1, kills))
            Assert.True(attempt.ReportDefeat(slot));

        Assert.Equal(atBoss, attempt.BossActive);
        Assert.True(attempt.Fail());
        Assert.False(attempt.ReportDefeat(atBoss ? stage.FieldMonsterCount + 1 : 2));
        Assert.False(attempt.IsCleared);

        int retryId = attempt.NextStageId(FieldHuntCatalog.Count);
        Assert.Equal(id, retryId);
        var retry = new FieldHuntAttempt(FieldHuntCatalog.Find(retryId)!);
        Assert.Equal(stage.FieldMonsterCount, retry.RemainingFieldMonsters);
        Assert.False(retry.BossActive);
        Assert.All(Enumerable.Range(1, stage.FieldMonsterCount), slot => Assert.True(retry.IsAlive(slot)));
    }

    [Fact]
    public void LastStage_BossAppearsAfterWaveAndVictorySelectsTheSameStage()
    {
        var stage = Assert.IsType<FieldHuntStage>(FieldHuntCatalog.Find(10));
        var attempt = new FieldHuntAttempt(stage);
        int boss = stage.FieldMonsterCount + 1;

        foreach (int slot in Enumerable.Range(1, stage.FieldMonsterCount))
        {
            Assert.False(attempt.BossActive);
            Assert.False(attempt.ReportDefeat(boss));
            Assert.True(attempt.ReportDefeat(slot));
        }

        Assert.Equal(0, attempt.RemainingFieldMonsters);
        Assert.True(attempt.BossActive);
        Assert.False(attempt.IsCleared);
        Assert.True(attempt.ReportDefeat(boss));
        Assert.False(attempt.ReportDefeat(boss));
        Assert.True(attempt.IsCleared);

        int repeatId = attempt.NextStageId(FieldHuntCatalog.Count);
        Assert.Equal(10, repeatId);
        var repeat = new FieldHuntAttempt(FieldHuntCatalog.Find(repeatId)!);
        Assert.Equal(20, repeat.RemainingFieldMonsters);
        Assert.False(repeat.BossActive);
    }

    [Theory]
    [InlineData("few")]
    [InlineData("many")]
    [InlineData("earlyBoss")]
    [InlineData("noFinalBoss")]
    [InlineData("unknownField")]
    [InlineData("unknownBoss")]
    [InlineData("missingStage")]
    [InlineData("duplicateId")]
    [InlineData("missingCount")]
    public void InvalidChapterDataIsRejected(string mistake)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "chapter1-hunt.json");
        var rows = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        switch (mistake)
        {
            case "few": rows[0]!["FieldMonsterCount"] = 9; break;
            case "many": rows[0]!["FieldMonsterCount"] = 21; break;
            case "earlyBoss": rows[0]!["BossMonsterId"] = 2003; break;
            case "noFinalBoss": rows[9]!["BossMonsterId"] = null; break;
            case "unknownField": rows[0]!["FieldMonsterId"] = 9999; break;
            case "unknownBoss": rows[9]!["BossMonsterId"] = 9999; break;
            case "missingStage": rows.RemoveAt(4); break;
            case "duplicateId": rows[5]!["Id"] = 5; break;
            case "missingCount": rows[0]!.AsObject().Remove("FieldMonsterCount"); break;
            default: throw new ArgumentException("알 수 없는 챕터 테스트 항목입니다.", nameof(mistake));
        }

        string temp = Path.GetTempFileName();
        try
        {
            File.WriteAllText(temp, rows.ToJsonString());

            if (mistake == "missingCount")
                Assert.Throws<JsonException>(() => FieldHuntCatalog.LoadFromFile(temp));
            else
                Assert.Throws<InvalidDataException>(() => FieldHuntCatalog.LoadFromFile(temp));
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
