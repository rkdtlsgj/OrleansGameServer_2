using System.Collections.Concurrent;
using System.Diagnostics;

namespace OrleansGameServer.LoadTests;

internal sealed record RequestSample(string Operation, long StartedTimestamp, double Milliseconds, bool Success, string? Failure);

internal sealed record RequestSummary(string Operation, int Requests, int Failures, double MeanMs, double P50Ms, double P95Ms, double P99Ms, double MaxMs);

internal sealed class LoadMeasurements(long startTimestamp, long endTimestamp)
{
    private readonly ConcurrentQueue<RequestSample> _samples = new();
    private readonly long _startTimestamp = startTimestamp;
    private readonly long _endTimestamp = endTimestamp;
    internal RequestSample[] Samples => _samples.ToArray();
    internal double ElapsedSeconds
    {
        get
        {
            RequestSample[] samples = Samples;
            double lastCompletion = samples.Length == 0 ? _startTimestamp : samples.Max(sample => sample.StartedTimestamp + sample.Milliseconds * Stopwatch.Frequency / 1000d);
            double end = Math.Max(Math.Min(Stopwatch.GetTimestamp(), _endTimestamp), lastCompletion);
            return (end - _startTimestamp) / Stopwatch.Frequency;
        }
    }

    internal Dictionary<string, int> FailureCodes() => Samples.Where(sample => !sample.Success)
        .GroupBy(sample => sample.Failure ?? "Unknown").ToDictionary(group => group.Key, group => group.Count());

    internal void Record(RequestSample sample)
    {
        if (sample.StartedTimestamp >= _startTimestamp && sample.StartedTimestamp < _endTimestamp)
            _samples.Enqueue(sample);
    }

    internal RequestSummary[] Summarize()
    {
        RequestSample[] samples = Samples;
        return [Calculate("All", samples), .. samples.GroupBy(sample => sample.Operation)
            .OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => Calculate(group.Key, group))];
    }

    internal static RequestSummary Calculate(string operation, IEnumerable<RequestSample> samples)
    {
        RequestSample[] values = samples.ToArray();

        if (values.Length == 0)
            return new(operation, 0, 0, 0, 0, 0, 0, 0);

        double[] sorted = values.Select(sample => sample.Milliseconds).Order().ToArray();
        double Percentile(double fraction) => sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
        return new(operation, values.Length, values.Count(sample => !sample.Success), sorted.Average(),
            Percentile(0.5), Percentile(0.95), Percentile(0.99), sorted[^1]);
    }
}
