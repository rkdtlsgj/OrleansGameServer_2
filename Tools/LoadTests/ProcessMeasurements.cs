using System.Diagnostics;

namespace OrleansGameServer.LoadTests;

internal sealed record ProcessUsage(double AverageCpuPercent, double PeakWorkingSetMiB);

internal sealed class ProcessMeasurements(Process process)
{
    private TimeSpan _startCpu;
    private long _startTimestamp;
    private long _peakWorkingSet;
    private ProcessUsage? _result;

    internal async Task SampleAsync(CancellationToken token)
    {
        process.Refresh();
        _startCpu = process.TotalProcessorTime;
        _startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            while (true)
            {
                process.Refresh();
                _peakWorkingSet = Math.Max(_peakWorkingSet, process.WorkingSet64);
                await Task.Delay(250, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 측정 구간 종료이며 요청 오류가 아니다.
        }
        finally
        {
            process.Refresh();
            double elapsed = Stopwatch.GetElapsedTime(_startTimestamp).TotalSeconds;
            double cpu = (process.TotalProcessorTime - _startCpu).TotalSeconds / elapsed / Environment.ProcessorCount * 100;
            _result = new(cpu, Math.Max(_peakWorkingSet, process.WorkingSet64) / 1048576d);
        }
    }

    internal ProcessUsage Finish() => _result ?? throw new InvalidOperationException("측정 작업이 아직 종료되지 않았습니다.");
}
