using OrleansGameServer.LoadTests;

namespace OrleansGameServer.Tests.Performance;

public sealed class LoadTargetTests
{
    [Fact]
    public void NormalizePostgres_FixesSchemaAndDisablesSensitiveDiagnostics()
    {
        var options = new Npgsql.NpgsqlConnectionStringBuilder(TestDataGuard.NormalizePostgres("Host=localhost;Database=orleans_game_test;Include Error Detail=true;Log Parameters=true"));

        Assert.Equal("public", options.SearchPath);
        Assert.True(string.IsNullOrEmpty(options.Options));
        Assert.False(options.IncludeErrorDetail);
        Assert.False(options.LogParameters);
    }

    [Theory]
    [InlineData("Host=localhost;Database=orleans_game_test", true)]
    [InlineData("Host=127.0.0.1;Database=orleans_game_test", true)]
    [InlineData("Host=::1;Database=orleans_game_test", true)]
    [InlineData("Host=localhost;Database=orleans_game", false)]
    [InlineData("Host=example.invalid;Database=orleans_game_test", false)]
    [InlineData("Host=localhost,example.invalid;Database=orleans_game_test", false)]
    [InlineData("Host=127.0.0.1;Database=orleans_game_test_backup", false)]
    [InlineData("invalid", false)]
    [InlineData("Host=localhost;Database=orleans_game_test;Search Path=another_schema", false)]
    [InlineData("Host=localhost;Database=orleans_game_test;Options=-c search_path=another_schema", false)]
    [InlineData("Host=localhost;Database=orleans_game_test;Search Path=public", true)]
    public void PostgresTarget_OnlyAllowsLocalTestDatabase(string value, bool expected)
        => Assert.Equal(expected, TestDataGuard.IsAllowedPostgres(value));

    [Fact]
    public void Names_AcceptsOneRunAndMaximumAccountCount()
    {
        string[] names = Enumerable.Range(0, 160).Select(index => $"load_a1b2c3d4_{index:000}").ToArray();
        Assert.True(TestDataGuard.IsAllowedNames(names));
        Assert.True(TestDataGuard.IsAllowedNames([names[0]]));
    }

    [Fact]
    public void Names_RejectsExistingNamesDuplicatesAndMixedRuns()
    {
        Assert.False(TestDataGuard.IsAllowedNames(null));
        Assert.False(TestDataGuard.IsAllowedNames([]));
        Assert.False(TestDataGuard.IsAllowedNames(["test01"]));
        Assert.False(TestDataGuard.IsAllowedNames(["load_a1b2c3d4_000", "load_a1b2c3d4_000"]));
        Assert.False(TestDataGuard.IsAllowedNames(["load_a1b2c3d4_000", "load_01234567_001"]));
        Assert.False(TestDataGuard.IsAllowedNames(["load_A1B2C3D4_000"]));
        Assert.False(TestDataGuard.IsAllowedNames(["load_a1b2c3d4_160"]));
        Assert.False(TestDataGuard.IsAllowedNames(["load_a1b2c3d4_000\n"]));
        Assert.False(TestDataGuard.IsAllowedNames(Enumerable.Range(0, 161).Select(index => $"load_a1b2c3d4_{index:000}").ToArray()));
    }

    [Fact]
    public void Constructor_RejectsUnsafeTargetBeforeConnecting()
    {
        Assert.Throws<ArgumentException>(() => new TestDataGuard("Host=localhost;Database=orleans_game", ["load_a1b2c3d4_000"]));
        Assert.Throws<ArgumentException>(() => new TestDataGuard("Host=localhost;Database=orleans_game_test", ["test01"]));
    }
}
