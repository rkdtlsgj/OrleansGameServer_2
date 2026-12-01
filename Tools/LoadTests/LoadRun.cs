using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace OrleansGameServer.LoadTests;

internal sealed record PhaseReport(int Connections, int FieldUsers, int YachtUsers, bool Completed, string? Failure,
    double ElapsedSeconds, double RequestsPerSecond, RequestSummary Total, RequestSummary[] ByProtocol,
    Dictionary<string, int> FailureCodes, ProcessUsage? Server, ProcessUsage? Generator);

internal static class LoadRun
{
#if DEBUG
    internal const string GeneratorBuild = "Debug";
#else
    internal const string GeneratorBuild = "Release";
#endif
    internal static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static async Task<PhaseReport> RunPhaseAsync(LoadUser[] users, Process server, string output, CancellationToken token)
    {
        int fieldCount = users.Length * 4 / 5;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var sampling = new CancellationTokenSource();
        using Process generator = Process.GetCurrentProcess();
        var serverUsage = new ProcessMeasurements(server);
        var generatorUsage = new ProcessMeasurements(generator);
        Task[] sampleTasks = [];
        LoadMeasurements? measurements = null;
        string? failure = null;
        bool samplesCompleted = false;
        var workers = new List<Task>();

        async Task TrackAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // 예약한 종료 시각 뒤에는 새 요청을 보내지 않는다.
            }
            catch
            {
                stop.Cancel();
                throw;
            }
        }

        try
        {
            foreach (LoadUser user in users.Take(fieldCount))
                workers.Add(TrackAsync(() => LoadWorkloads.RunFieldAsync(user, stop.Token)));

            for (int index = fieldCount; index < users.Length; index += 2)
            {
                LoadUser first = users[index];
                LoadUser second = users[index + 1];
                workers.Add(TrackAsync(() => LoadWorkloads.RunYachtAsync(first, second, stop.Token)));
            }

            Task allWorkers = Task.WhenAll(workers);
            Task ready = Task.WhenAll(users.Select(user => user.Ready.Task));
            await Task.WhenAny(ready, allWorkers).WaitAsync(TimeSpan.FromSeconds(30), token);

            if (allWorkers.IsCompleted)
            {
                await allWorkers;
                throw new InvalidOperationException("WorkersStoppedBeforeMeasurement");
            }

            await ready;
            Console.WriteLine($"{users.Length}명: 모든 사냥·매칭 준비 완료, 5초 예열.");
            await Task.Delay(TimeSpan.FromSeconds(5), stop.Token);
            long start = Stopwatch.GetTimestamp();
            measurements = new LoadMeasurements(start, start + Stopwatch.Frequency * 60);

            foreach (LoadUser user in users)
                user.Connection.Observe = measurements.Record;

            sampleTasks = [serverUsage.SampleAsync(sampling.Token), generatorUsage.SampleAsync(sampling.Token)];
            sampling.CancelAfter(TimeSpan.FromSeconds(60));
            Console.WriteLine($"{users.Length}명: 60초 측정 시작.");
            stop.CancelAfter(TimeSpan.FromSeconds(60));
            await allWorkers;

            if (token.IsCancellationRequested)
                failure = "RunCanceled";
        }
        catch (Exception error)
        {
            failure = SafeFailure(error);
        }
        finally
        {
            stop.Cancel();
            try
            {
                await Task.WhenAll(workers);
            }
            catch (Exception error)
            {
                failure ??= SafeFailure(error);
            }

            sampling.Cancel();
            try
            {
                await Task.WhenAll(sampleTasks);
                samplesCompleted = sampleTasks.Length > 0;
            }
            catch (Exception error)
            {
                failure ??= "ResourceSampling:" + error.GetType().Name;
            }

            try
            {
                foreach (LoadUser user in users)
                    user.Connection.Observe = null;

                await Task.WhenAll(users.Select(user => user.CloseAsync()));
            }
            catch (Exception error)
            {
                failure ??= "Close:" + error.GetType().Name;
            }
        }

        RequestSummary[] summaries = measurements?.Summarize() ?? [LoadMeasurements.Calculate("All", [])];
        RequestSummary total = summaries[0];
        double elapsed = measurements?.ElapsedSeconds ?? 0;
        var report = new PhaseReport(users.Length, fieldCount, users.Length - fieldCount,
            failure is null && total.Failures == 0 && total.Requests > 0, failure, elapsed,
            elapsed > 0 ? total.Requests / elapsed : 0, total, summaries.Skip(1).ToArray(),
            measurements?.FailureCodes() ?? [], samplesCompleted ? serverUsage.Finish() : null,
            samplesCompleted ? generatorUsage.Finish() : null);
        await File.WriteAllTextAsync(Path.Combine(output, $"phase-{users.Length}.json"), JsonSerializer.Serialize(report, JsonOptions));
        await File.WriteAllTextAsync(Path.Combine(output, $"requests-{users.Length}.json"), JsonSerializer.Serialize(measurements?.Samples ?? [], JsonOptions));
        return report;
    }

    private static string SafeFailure(Exception error) => error is LoadRequestException request ? request.FailureCode : error.GetType().Name;

    internal static string MakeReport(List<PhaseReport> phases, bool verified, bool cleaned, int receipts)
    {
        var text = new StringBuilder("# 로컬 TCP 혼합 부하 측정\n\n");
        text.AppendLine($"서버 Release, 발생기 {GeneratorBuild}. 같은 Windows PC에서 서버·발생기·PostgreSQL·Redis 실행. 단계마다 서버를 재시작하고 새 계정을 사용한다. 필드 80%/야추 20%, 예열 5초/측정 60초, 요청 제한 5초. 필드 루프와 야추 행동/상대 조회 사이에 200ms 쉬며 필드 5주기마다 추가 조회, 클리어 재조회·Next와 매칭·퇴장은 연속 호출한다. 로그인·준비·정리는 집계 제외. 전체 요청의 nearest-rank p95이며 실패 요청 지연도 포함한다.");
        text.AppendLine("\n| 연결 | 필드/야추 | 요청 | 통신·응답 오류 | req/s | 평균 ms | p95 ms | 서버 CPU % | 서버 최대 MiB | 완료 |\n|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|");

        foreach (PhaseReport phase in phases)
            text.AppendLine(FormattableString.Invariant($"| {phase.Connections} | {phase.FieldUsers}/{phase.YachtUsers} | {phase.Total.Requests} | {phase.Total.Failures} | {phase.RequestsPerSecond:F1} | {phase.Total.MeanMs:F2} | {phase.Total.P95Ms:F2} | {phase.Server?.AverageCpuPercent:F2} | {phase.Server?.PeakWorkingSetMiB:F1} | {(phase.Completed ? "예" : "아니오")} |"));

        foreach (PhaseReport phase in phases.Where(phase => !phase.Completed))
            text.AppendLine($"\n{phase.Connections}명 단계 실패: {phase.Failure ?? "RequestFailure"}. 통신 오류 수와 별개로 게임 결과 검증 실패도 단계 실패로 처리한다.");

        text.AppendLine($"\n보상/잔액 대조: {(verified ? "통과" : "미확인")}, 클리어 영수증 {receipts}건. 소유 데이터 정리 및 기존 데이터 일치: {(cleaned ? "통과" : "미확인")}.");
        text.AppendLine("\nCPU는 전체 논리 코어 대비 서버 프로세스 사용률이다. DB·Redis CPU는 포함하지 않는다. 원시 요청과 프로토콜별 지연, 부하 발생기 사용률, 환경 정보는 같은 폴더의 JSON에서 확인한다. 처리량 분모는 예정 측정 구간과 진행 중 요청 완료 시각 중 늦은 시각까지다. 이 결과는 해당 요청 비율·주기에서의 단일 실행이며 최대 수용 인원·포화 처리량·운영 환경 성능을 입증하지 않는다.");
        return text.ToString();
    }
}
