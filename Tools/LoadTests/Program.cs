using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using OrleansGameServer.LoadTests;

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length == 0)
{
    Console.WriteLine("DB에는 접속하지 않았습니다. 새 계정 160개, 동시 접속 10/50/100명, 필드 80%·야추 20%를 측정합니다.");
    Console.WriteLine("로컬 orleans_game_test와 Redis 16389만 사용하고 이번 계정만 정리합니다.");
    Console.WriteLine("대상·범위 승인 후 Visual Studio의 '승인된 테스트 DB 측정' 프로필을 선택하세요. Release 서버 빌드와 ORLEANS_GAME_TEST_POSTGRES 설정이 필요합니다.");
    return 0;
}

if (args.Length != 1 || args[0] != "--run-approved")
{
    Console.Error.WriteLine("지원하지 않는 실행 인자입니다.");
    return 2;
}

string? postgres = Environment.GetEnvironmentVariable("ORLEANS_GAME_TEST_POSTGRES");

if (string.IsNullOrWhiteSpace(postgres) || !TestDataGuard.IsAllowedPostgres(postgres))
{
    Console.Error.WriteLine("ORLEANS_GAME_TEST_POSTGRES에 로컬 orleans_game_test 설정이 필요합니다. 접속하지 않았습니다.");
    return 2;
}

string repository;
postgres = TestDataGuard.NormalizePostgres(postgres);
try
{
    repository = OwnedServers.FindRepository();
    OwnedServers.ValidateFilesAndPorts(repository);
}
catch (Exception error)
{
    Console.Error.WriteLine($"실행 전 검사 실패: {error.GetType().Name}. Release 빌드·Redis 설치·포트 점유를 확인하세요.");
    return 2;
}

string runId = Guid.NewGuid().ToString("N")[..8];
string output = Path.Combine(repository, "TestResults", "load-test-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + runId);
Directory.CreateDirectory(output);
string[] names = Enumerable.Range(0, 160).Select(index => $"load_{runId}_{index:000}").ToArray();
await File.WriteAllTextAsync(Path.Combine(output, "reserved-accounts.json"), JsonSerializer.Serialize(names));
LoadUser[] users = names.Select(name => new LoadUser(name, Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)))).ToArray();
using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(15));
Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; lifetime.Cancel(); };
using var servers = new OwnedServers();
await using var guard = new TestDataGuard(postgres, names);
var phases = new List<PhaseReport>();
var environment = new
{
    StartedAtUtc = DateTimeOffset.UtcNow,
    OS = RuntimeInformation.OSDescription,
    Runtime = RuntimeInformation.FrameworkDescription,
    Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    LogicalProcessors = Environment.ProcessorCount,
    AvailableMemoryMiB = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1048576,
    ServerBuild = "Release",
    GeneratorBuild = LoadRun.GeneratorBuild,
    ServerSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(repository, "OrleansGameServer/bin/Release/net10.0/OrleansGameServer.dll")))),
    SameMachine = true,
    PostgresDatabase = "orleans_game_test",
    RedisPort = 16389,
    WarmupSeconds = 5,
    PlannedMeasurementSeconds = 60,
    RequestDelayMilliseconds = 200,
    RequestTimeoutSeconds = 5
};
bool prepared = false;
bool verified = false;
string? failure = null;

try
{
    await servers.StartRedisAsync(output, lifetime.Token);
    await guard.PrepareAsync();
    prepared = true;
    int offset = 0;

    foreach (int count in new[] { 10, 50, 100 })
    {
        await servers.StartServerAsync(repository, postgres, lifetime.Token);
        LoadUser[] phaseUsers = users.Skip(offset).Take(count).ToArray();
        offset += count;
        Console.WriteLine($"{count}명: 새 계정·기본 편성을 준비합니다.");
        await Parallel.ForEachAsync(phaseUsers, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = lifetime.Token },
            async (user, token) => await user.PrepareAsync(token));
        PhaseReport report = await LoadRun.RunPhaseAsync(phaseUsers, servers.Server, output, lifetime.Token);
        phases.Add(report);
        servers.StopServer();
        Console.WriteLine($"{count}명: 요청 {report.Total.Requests}, 실패 {report.Total.Failures}, p95 {report.Total.P95Ms:F2}ms, {report.RequestsPerSecond:F1} req/s.");

        if (!report.Completed)
            throw new InvalidOperationException("PhaseFailed");
    }

    await guard.VerifyAsync(users);
    verified = true;
    Console.WriteLine($"DB 대조 완료: 계정 {guard.VerifiedAccountCount}개, 클리어 영수증 {guard.ClearReceiptCount}건.");
}
catch (Exception error)
{
    failure = error.GetType().Name;
    Console.Error.WriteLine($"측정을 완료하지 못했습니다: {failure}. 성공한 단계와 실패를 구분합니다.");
}
finally
{
    try
    {
        // 서버가 더 쓰지 못하게 중지한 뒤 소유 데이터만 정리한다.
        servers.StopServer();

        foreach (LoadUser user in users)
        {
            if (user.Connection is not null)
                await user.Connection.DisposeAsync();
        }

        if (prepared)
            await guard.CleanupAsync(Path.Combine(output, "owned-accounts.json"));
    }
    catch (Exception error)
    {
        failure = "Cleanup:" + error.GetType().Name;
        Console.Error.WriteLine("테스트 데이터 정리를 확인하지 못했습니다. 전체 완료로 보고하지 않습니다.");
    }

    var result = new { Environment = environment, Completed = verified && guard.CleanupSucceeded && failure is null,
        Failure = failure, VerifiedAccounts = guard.VerifiedAccountCount, ClearReceipts = guard.ClearReceiptCount,
        CleanupSucceeded = guard.CleanupSucceeded, Phases = phases };
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(result, LoadRun.JsonOptions));
    await File.WriteAllTextAsync(Path.Combine(output, "report.md"), LoadRun.MakeReport(phases, verified, guard.CleanupSucceeded, guard.ClearReceiptCount));
    Console.WriteLine($"결과 폴더: {output}");
}

return verified && guard.CleanupSucceeded && failure is null ? 0 : 1;
