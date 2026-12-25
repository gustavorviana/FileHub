using FileHub.Memory;
using FileHub.OracleObjectStorage.Tests.Fakes;
using Oci.ObjectstorageService.Models;

namespace FileHub.OracleObjectStorage.Tests;

/// <summary>
/// The directory copy that takes options, for the OCI driver: the progress of
/// a copy the service makes itself (object by object, against a total from
/// one more listing), the progress of a copy that streams to another driver,
/// and the checks of a copy without options. Runs against the in-memory OCI
/// fake.
/// </summary>
public class OracleObjectStorageDirectoryCopyOptionsTests
{
    // 5 + 11 + 20 bytes in three levels.
    private const long TreeLength = 36;

    private static (OracleObjectStorageFileHub Hub, InMemoryOciClient Client) NewHub()
    {
        var client = new InMemoryOciClient();
        return (OracleObjectStorageFileHub.FromOciClient(client), client);
    }

    private static DirectoryEntry NewTree(DirectoryEntry root)
    {
        var source = root.CreateDirectory("source");
        source.CreateFile("a.txt").SetBytes(new byte[5]);
        var inner = source.CreateDirectory("inner");
        inner.CreateFile("b.bin").SetBytes(new byte[11]);
        inner.CreateDirectory("deep").CreateFile("c.bin").SetBytes(new byte[20]);
        return root.OpenDirectory("source");
    }

    private static async Task<DirectoryEntry> Copy(bool async, DirectoryEntry source, DirectoryEntry destination, string name, DirectoryCopyOptions options)
        => async
            ? await source.CopyToAsync(destination, name, options)
            : source.CopyTo(destination, name, options);

    private static void AssertTreeCopied(DirectoryEntry copy)
    {
        Assert.Equal(5, copy.OpenFile("a.txt").ReadAllBytes().Length);
        Assert.Equal(11, copy.OpenFile("inner/b.bin").ReadAllBytes().Length);
        Assert.Equal(20, copy.OpenFile("inner/deep/c.bin").ReadAllBytes().Length);
    }

    private static void AssertReportsOfTheTree(IReadOnlyList<TransferStatus> reports)
    {
        Assert.NotEmpty(reports);
        long previous = -1;
        foreach (var report in reports)
        {
            Assert.Equal(TreeLength, report.TotalBytes);
            Assert.True(report.BytesTransferred > previous, $"a report went back or repeated: {report.BytesTransferred} after {previous}");
            previous = report.BytesTransferred;
        }
        Assert.Equal(TreeLength, reports[^1].BytesTransferred);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_InsideTheBucket_WithProgress_ReportsObjectByObject_AgainstTheTotal(bool async)
    {
        var (hub, client) = NewHub();
        using var _ = hub;
        var source = NewTree(hub.Root);
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, hub.Root, "copy", new DirectoryCopyOptions { Progress = progress });

        AssertTreeCopied(copy);
        AssertTreeCopied(hub.Root.OpenDirectory("copy"));
        AssertReportsOfTheTree(progress.Reports);
        // The service made the copies, so the count moves once per object
        // that has bytes.
        Assert.Equal(new long[] { 5, 16, 36 }, progress.Reports.Select(r => r.BytesTransferred).Where(b => b > 0));
        Assert.True(client.CopyInvocationCount >= 3);
    }

    // The service says how far each copy is while the driver waits for it:
    // the count of the directory moves inside the object, not only when the
    // object is done.
    [Fact]
    public async Task Copy_InsideTheBucket_WithProgress_FollowsWhatTheServiceReportsOfEachObject()
    {
        var (hub, client) = NewHub();
        using var _ = hub;
        // One object and no directory marker, so the copy being waited for
        // is this object's.
        hub.Root.CreateFile("source/large.bin").SetBytes(new byte[1000]);
        var source = hub.Root.OpenDirectory("source");
        var progress = new RecordingProgress();
        var workRequest = client.NewWorkRequestHandle(WorkRequest.StatusEnum.InProgress, initialPercentComplete: 0);

        var copying = source.CopyToAsync(hub.Root, "copy", new DirectoryCopyOptions { Progress = progress });
        workRequest.SetState(WorkRequest.StatusEnum.InProgress, percentComplete: 25);
        Assert.True(Reported(progress, 250), "25% of the object was not reported");
        Assert.False(copying.IsCompleted);
        workRequest.SetState(WorkRequest.StatusEnum.InProgress, percentComplete: 60);
        Assert.True(Reported(progress, 600), "60% of the object was not reported");
        Assert.False(copying.IsCompleted);
        workRequest.SetState(WorkRequest.StatusEnum.Completed, percentComplete: 100);
        var copy = await copying;

        Assert.Equal(1000, copy.OpenFile("large.bin").ReadAllBytes().Length);
        var reports = progress.Reports;
        Assert.All(reports, r => Assert.Equal(1000, r.TotalBytes));
        Assert.Equal(reports.Select(r => r.BytesTransferred).OrderBy(b => b), reports.Select(r => r.BytesTransferred));
        Assert.Equal(1000, reports[^1].BytesTransferred);
    }

    private static bool Reported(RecordingProgress progress, long bytes)
        => SpinWait.SpinUntil(() => progress.Reports.Any(r => r.BytesTransferred == bytes), TimeSpan.FromSeconds(10));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithOptions_AndNoSink_CopiesAsTheCopyWithoutOptions(bool async)
    {
        var (hub, client) = NewHub();
        using var _ = hub;
        var source = NewTree(hub.Root);

        if (async)
            await source.CopyToAsync(hub.Root, "plain");
        else
            source.CopyTo(hub.Root, "plain");
        var plainCopies = client.CopyInvocationCount;
        var copy = await Copy(async, source, hub.Root, "copy", new DirectoryCopyOptions());

        Assert.Equal(plainCopies, client.CopyInvocationCount - plainCopies);
        AssertTreeCopied(copy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_UnderANestedName_WithProgress_ReportsTheWholeTree(bool async)
    {
        var (hub, _) = NewHub();
        using var __ = hub;
        var source = NewTree(hub.Root);
        var progress = new RecordingProgress();

        await Copy(async, source, hub.Root, "x/y/copy", new DirectoryCopyOptions { Progress = progress });

        AssertTreeCopied(hub.Root.OpenDirectory("x/y/copy"));
        AssertReportsOfTheTree(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_IntoAnotherDriver_WithProgress_ReportsTheWholeTree(bool async)
    {
        var (hub, client) = NewHub();
        using var _ = hub;
        var source = NewTree(hub.Root);
        var memory = new MemoryFileHub();
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, memory.Root, "copy", new DirectoryCopyOptions { Progress = progress });

        AssertTreeCopied(copy);
        AssertReportsOfTheTree(progress.Reports);
        Assert.Equal(0, client.CopyInvocationCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithoutOverwrite_OntoAnExistingDirectory_Throws_AndReportsNothing(bool async)
    {
        var (hub, client) = NewHub();
        using var _ = hub;
        var source = NewTree(hub.Root);
        hub.Root.CreateDirectory("taken").CreateFile("kept.txt").SetText("kept");
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Copy(async, source, hub.Root, "taken", new DirectoryCopyOptions { Progress = progress }));

        Assert.Equal(0, client.CopyInvocationCount);
        Assert.Empty(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_Overwriting_WithProgress_MergesIntoTheDirectory(bool async)
    {
        var (hub, _) = NewHub();
        using var __ = hub;
        var source = NewTree(hub.Root);
        var taken = hub.Root.CreateDirectory("taken");
        taken.CreateFile("kept.txt").SetText("kept");
        taken.CreateFile("a.txt").SetBytes(new byte[99]);
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, hub.Root, "taken", new DirectoryCopyOptions { Overwrite = true, Progress = progress });

        AssertTreeCopied(copy);
        Assert.Equal("kept", hub.Root.OpenFile("taken/kept.txt").ReadAllText());
        AssertReportsOfTheTree(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_OntoItself_Throws_AndReportsNothing(bool async)
    {
        var (hub, client) = NewHub();
        using var _ = hub;
        var source = NewTree(hub.Root);
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<FileAlreadyExistsException>(
            () => Copy(async, source, hub.Root, "source", new DirectoryCopyOptions { Overwrite = true, Progress = progress }));

        Assert.Equal(0, client.CopyInvocationCount);
        Assert.Empty(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_IntoItsOwnDescendant_Throws_AndReportsNothing(bool async)
    {
        var (hub, client) = NewHub();
        using var _ = hub;
        var source = NewTree(hub.Root);
        var inner = source.OpenDirectory("inner");
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<FileHubException>(
            () => Copy(async, source, inner, "copied", new DirectoryCopyOptions { Overwrite = true, Progress = progress }));

        Assert.Equal(0, client.CopyInvocationCount);
        Assert.Empty(progress.Reports);
    }
}
