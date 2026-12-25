using FileHub.Memory;

namespace FileHub.Ftp.Tests;

/// <summary>
/// The directory copy that takes options, for the FTP driver: the progress
/// of the whole tree, file by file, and the checks of a copy without
/// options. Runs against the in-memory FTP server.
/// </summary>
public class FtpDirectoryCopyOptionsTests : FtpTestBase
{
    // 5 + 11 + 20 bytes in three levels.
    private const long TreeLength = 36;

    private DirectoryEntry NewTree()
    {
        var source = Root.CreateDirectory("source");
        source.CreateFile("a.txt").SetBytes(new byte[5]);
        var inner = source.CreateDirectory("inner");
        inner.CreateFile("b.bin").SetBytes(new byte[11]);
        inner.CreateDirectory("deep").CreateFile("c.bin").SetBytes(new byte[20]);
        return Root.OpenDirectory("source");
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
    public async Task Copy_OnTheServer_WithProgress_ReportsTheWholeTree_FileByFile(bool async)
    {
        var source = NewTree();
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, Root, "copy", new DirectoryCopyOptions { Progress = progress });

        AssertTreeCopied(copy);
        AssertTreeCopied(Root.OpenDirectory("copy"));
        AssertReportsOfTheTree(progress.Reports);
        Assert.Contains(progress.Reports, r => r.BytesTransferred > 0 && r.BytesTransferred < TreeLength);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithOptions_AndNoSink_CopiesTheTree(bool async)
    {
        var source = NewTree();

        var copy = await Copy(async, source, Root, "copy", new DirectoryCopyOptions());

        AssertTreeCopied(copy);
        AssertTreeCopied(Root.OpenDirectory("source"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_IntoAnotherDriver_WithProgress_ReportsTheWholeTree(bool async)
    {
        var source = NewTree();
        var memory = new MemoryFileHub();
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, memory.Root, "copy", new DirectoryCopyOptions { Progress = progress });

        AssertTreeCopied(copy);
        AssertReportsOfTheTree(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithoutOverwrite_OntoAnExistingDirectory_Throws_AndReportsNothing(bool async)
    {
        var source = NewTree();
        Root.CreateDirectory("taken").CreateFile("kept.txt").SetText("kept");
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Copy(async, source, Root, "taken", new DirectoryCopyOptions { Progress = progress }));

        Assert.False(Root.FileExists("taken/a.txt"));
        Assert.Empty(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_Overwriting_WithProgress_MergesIntoTheDirectory(bool async)
    {
        var source = NewTree();
        var taken = Root.CreateDirectory("taken");
        taken.CreateFile("kept.txt").SetText("kept");
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, Root, "taken", new DirectoryCopyOptions { Overwrite = true, Progress = progress });

        AssertTreeCopied(copy);
        Assert.Equal("kept", Root.OpenFile("taken/kept.txt").ReadAllText());
        AssertReportsOfTheTree(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_OntoItself_Throws_AndReportsNothing(bool async)
    {
        var source = NewTree();
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<FileAlreadyExistsException>(
            () => Copy(async, source, Root, "source", new DirectoryCopyOptions { Overwrite = true, Progress = progress }));

        Assert.Empty(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_IntoItsOwnDescendant_Throws_AndReportsNothing(bool async)
    {
        var source = NewTree();
        var inner = source.OpenDirectory("inner");
        var progress = new RecordingProgress();

        await Assert.ThrowsAsync<FileHubException>(
            () => Copy(async, source, inner, "copied", new DirectoryCopyOptions { Overwrite = true, Progress = progress }));

        Assert.False(Root.DirectoryExists("source/inner/copied"));
        Assert.Empty(progress.Reports);
    }
}
