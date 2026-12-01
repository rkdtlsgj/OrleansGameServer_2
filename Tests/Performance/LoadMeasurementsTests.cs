using OrleansGameServer.LoadTests;

namespace OrleansGameServer.Tests.Performance;

public class LoadMeasurementsTests
{
    [Fact]
    public void Report_ShowsGameValidationFailureEvenWhenPacketsSucceeded()
    {
        var summary = new RequestSummary("All", 10, 0, 1, 1, 1, 1, 1);
        var phase = new PhaseReport(10, 8, 2, false, "ChangedClearReceipt", 1, 10, summary, [], [], null, null);

        string report = LoadRun.MakeReport([phase], false, true, 0);

        Assert.Contains("ChangedClearReceipt", report);
        Assert.Contains("미확인", report);
        Assert.Contains("아니오", report);
    }

    [Fact]
    public void Calculate_UsesNearestRankAndIncludesFailures()
    {
        var samples = Enumerable.Range(1, 100).Select(value => new RequestSample("FieldHunt", value, value, value < 100, value == 100 ? "Timeout" : null));
        RequestSummary result = LoadMeasurements.Calculate("FieldHunt", samples);

        Assert.Equal(new RequestSummary("FieldHunt", 100, 1, 50.5, 50, 95, 99, 100), result);
    }

    [Fact]
    public void Calculate_EmptySamplesHaveZeroCountsAndNoInvalidNumbers()
    {
        Assert.Equal(new RequestSummary("All", 0, 0, 0, 0, 0, 0, 0), LoadMeasurements.Calculate("All", []));
    }

    [Fact]
    public void Record_ExcludesWarmupAndCleanupButIncludesLateCompletion()
    {
        var measurements = new LoadMeasurements(100, 200);
        measurements.Record(new("Ping", 99, 1000, true, null));
        measurements.Record(new("FieldHunt", 100, 3, true, null));
        measurements.Record(new("FieldHunt", 199, 5000, false, "Timeout"));
        measurements.Record(new("Logout", 200, 1, true, null));

        RequestSummary[] results = measurements.Summarize();

        Assert.Equal(2, results.Length);
        Assert.Equal(2, results.Single(row => row.Operation == "All").Requests);
        Assert.Equal(1, results.Single(row => row.Operation == "FieldHunt").Failures);
        Assert.Equal(5000, results[0].MaxMs);
    }
}
