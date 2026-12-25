using FileHub.OracleObjectStorage.Internal;
using Oci.ObjectstorageService.Models;

namespace FileHub.OracleObjectStorage.Tests;

/// <summary>
/// The wait for a work request of the real client, over a scripted source of
/// states instead of the service: what it hands to the progress sink is the
/// percentage the service reports, from 0 to 100, which is what the copy's
/// progress turns into bytes.
/// </summary>
public class OciWorkRequestWaitTests
{
    private static Func<CancellationToken, Task<(WorkRequest.StatusEnum Status, float? PercentComplete)>> Scripted(
        params (WorkRequest.StatusEnum Status, float? PercentComplete)[] states)
    {
        var next = 0;
        return _ => Task.FromResult(states[Math.Min(next++, states.Length - 1)]);
    }

    [Fact]
    public async Task Wait_HandsThePercentageOfTheService_Unchanged()
    {
        var states = Scripted(
            (WorkRequest.StatusEnum.InProgress, 25f),
            (WorkRequest.StatusEnum.InProgress, 60f),
            (WorkRequest.StatusEnum.Completed, 100f));
        var percentages = new List<float>();

        var status = await OciWorkRequestHandle.WaitForTerminalStateAsync(states, "work-request", new Percentages(percentages), CancellationToken.None);

        Assert.Equal(WorkRequest.StatusEnum.Completed, status);
        Assert.Equal(new[] { 25f, 60f, 100f }, percentages);
    }

    [Fact]
    public async Task Wait_ThroughTheCopysProgress_ReportsThatShareOfTheObjectsBytes()
    {
        var states = Scripted(
            (WorkRequest.StatusEnum.InProgress, 25f),
            (WorkRequest.StatusEnum.InProgress, 60f),
            (WorkRequest.StatusEnum.Completed, 100f));
        var progress = new RecordingProgress();

        await OciWorkRequestHandle.WaitForTerminalStateAsync(states, "work-request", TransferStatusProgress.FromCallback(1000, progress), CancellationToken.None);

        Assert.Equal(new long[] { 250, 600, 1000 }, progress.Reports.Select(r => r.BytesTransferred));
        Assert.All(progress.Reports, r => Assert.Equal(1000, r.TotalBytes));
    }

    [Fact]
    public async Task Wait_WithoutAPercentage_ReportsNothing_AndStillEnds()
    {
        var states = Scripted(
            (WorkRequest.StatusEnum.Accepted, null),
            (WorkRequest.StatusEnum.Completed, null));
        var percentages = new List<float>();

        var status = await OciWorkRequestHandle.WaitForTerminalStateAsync(states, "work-request", new Percentages(percentages), CancellationToken.None);

        Assert.Equal(WorkRequest.StatusEnum.Completed, status);
        Assert.Empty(percentages);
    }

    private sealed class Percentages : IProgress<float>
    {
        private readonly List<float> _values;

        public Percentages(List<float> values) => _values = values;

        public void Report(float value) => _values.Add(value);
    }
}
