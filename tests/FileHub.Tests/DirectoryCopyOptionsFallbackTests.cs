using FileHub.Memory;

namespace FileHub.Tests;

/// <summary>
/// What <see cref="DirectoryEntry"/> does with <see cref="DirectoryCopyOptions"/>
/// for a driver that does not handle them: the copy is still the driver's own,
/// with whatever it checks, and the progress sink gets the total once.
/// </summary>
public class DirectoryCopyOptionsFallbackTests
{
    private static (PlainDirectory Source, DirectoryEntry Destination) NewTree(MemoryFileHub hub)
    {
        var source = hub.Root.CreateDirectory("source");
        source.CreateFile("a.txt", new byte[5]);
        source.CreateDirectory("inner").CreateFile("b.txt", new byte[11]);
        return (new PlainDirectory(source), hub.Root.CreateDirectory("destination"));
    }

    private static async Task<DirectoryEntry> Copy(bool async, DirectoryEntry source, DirectoryEntry destination, string name, DirectoryCopyOptions options)
        => async
            ? await source.CopyToAsync(destination, name, options)
            : source.CopyTo(destination, name, options);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithProgress_TheDriversOwnCopyRuns_AndTheSinkGetsTheTotalOnce(bool async)
    {
        var hub = new MemoryFileHub();
        var (source, destination) = NewTree(hub);
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, destination, "copy", new DirectoryCopyOptions { Progress = progress });

        Assert.Equal(1, source.OwnCopies);
        Assert.Equal(5, copy.OpenFile("a.txt").Length);
        Assert.Equal(11, copy.OpenFile("inner/b.txt").Length);
        var report = Assert.Single(progress.Reports);
        Assert.Equal(16, report.BytesTransferred);
        Assert.Equal(16, report.TotalBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutProgress_TheDriversOwnCopyRuns_WithTheOverwriteGiven(bool async)
    {
        var hub = new MemoryFileHub();
        var (source, destination) = NewTree(hub);
        destination.CreateDirectory("taken");

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Copy(async, source, destination, "taken", new DirectoryCopyOptions()));
        var copy = await Copy(async, source, destination, "taken", new DirectoryCopyOptions { Overwrite = true });

        Assert.Equal(2, source.OwnCopies);
        Assert.Equal(5, copy.OpenFile("a.txt").Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithProgress_WhatTheDriverRefuses_IsRefused_AndNothingIsReported(bool async)
    {
        var hub = new MemoryFileHub();
        var (source, destination) = NewTree(hub);
        source.RefusesCopies = true;
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<FileHubException>(() => Copy(async, source, destination, "copy", new DirectoryCopyOptions { Progress = progress }));

        Assert.False(destination.DirectoryExists("copy"));
        Assert.Empty(progress.Reports);
    }
}
