using FileHub.AmazonS3.Tests.Fakes;
using FileHub.Memory;

namespace FileHub.AmazonS3.Tests;

/// <summary>
/// The directory copy that takes options, for the S3 driver: the progress of
/// a copy S3 makes itself (object by object, against a total from one more
/// listing), the progress of a copy that streams to another driver, and the
/// checks of a copy without options. Runs against the in-memory S3 fake.
/// </summary>
public class AmazonS3DirectoryCopyOptionsTests
{
    // 5 + 11 + 20 bytes in three levels.
    private const long TreeLength = 36;

    private static (AmazonS3FileHub Hub, InMemoryS3Client Client) NewHub()
    {
        var client = new InMemoryS3Client(bucket: "b", region: "us-east-1");
        return (AmazonS3FileHub.FromS3Client(client), client);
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
        // S3 made the copies, so the count moves once per object that has
        // bytes (the first report, of zero, is the directory's own marker).
        Assert.Equal(new long[] { 5, 16, 36 }, progress.Reports.Select(r => r.BytesTransferred).Where(b => b > 0));
        Assert.True(client.CopyInvocationCount >= 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_InsideTheBucket_ListsThePrefixOnceMore_OnlyWhenThereIsASink(bool async)
    {
        async Task<int> ListingsOfACopy(DirectoryCopyOptions options)
        {
            var (hub, client) = NewHub();
            using var _ = hub;
            var source = NewTree(hub.Root);
            var before = client.ListInvocationCount;
            await Copy(async, source, hub.Root, "copy", options);
            return client.ListInvocationCount - before;
        }

        var plain = await ListingsOfACopy(new DirectoryCopyOptions());
        var withSink = await ListingsOfACopy(new DirectoryCopyOptions { Progress = new RecordingProgress() });

        Assert.Equal(plain + 1, withSink);
    }

    // What the documentation warns about: a sink makes the tree be listed
    // twice instead of once when the copy streams to another driver.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_IntoAnotherDriver_ListsTheTreeTwice_OnlyWhenThereIsASink(bool async)
    {
        async Task<int> ListingsOfACopy(DirectoryCopyOptions options)
        {
            var (hub, client) = NewHub();
            using var _ = hub;
            var source = NewTree(hub.Root);
            var before = client.ListInvocationCount;
            await Copy(async, source, new MemoryFileHub().Root, "copy", options);
            return client.ListInvocationCount - before;
        }

        var plain = await ListingsOfACopy(new DirectoryCopyOptions());
        var withSink = await ListingsOfACopy(new DirectoryCopyOptions { Progress = new RecordingProgress() });

        Assert.True(plain > 0);
        Assert.Equal(plain * 2, withSink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithOptions_AndNoSink_CostsWhatTheCopyWithoutOptionsCosts(bool async)
    {
        var (plainHub, plainClient) = NewHub();
        using var _ = plainHub;
        var plainSource = NewTree(plainHub.Root);
        var plainBefore = (plainClient.ListInvocationCount, plainClient.CopyInvocationCount, plainClient.HeadInvocationCount);
        if (async)
            await plainSource.CopyToAsync(plainHub.Root, "copy", overwrite: true);
        else
            plainSource.CopyTo(plainHub.Root, "copy", overwrite: true);
        var plainAfter = (plainClient.ListInvocationCount, plainClient.CopyInvocationCount, plainClient.HeadInvocationCount);

        var (hub, client) = NewHub();
        using var __ = hub;
        var source = NewTree(hub.Root);
        var before = (client.ListInvocationCount, client.CopyInvocationCount, client.HeadInvocationCount);
        var copy = await Copy(async, source, hub.Root, "copy", new DirectoryCopyOptions { Overwrite = true });
        var after = (client.ListInvocationCount, client.CopyInvocationCount, client.HeadInvocationCount);

        Assert.Equal(plainAfter.ListInvocationCount - plainBefore.ListInvocationCount, after.ListInvocationCount - before.ListInvocationCount);
        Assert.Equal(plainAfter.CopyInvocationCount - plainBefore.CopyInvocationCount, after.CopyInvocationCount - before.CopyInvocationCount);
        Assert.Equal(plainAfter.HeadInvocationCount - plainBefore.HeadInvocationCount, after.HeadInvocationCount - before.HeadInvocationCount);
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
        var copies = client.CopyInvocationCount;

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Copy(async, source, hub.Root, "taken", new DirectoryCopyOptions { Progress = progress }));

        Assert.Equal(copies, client.CopyInvocationCount);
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
