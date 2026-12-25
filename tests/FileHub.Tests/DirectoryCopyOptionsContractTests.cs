using FileHub.Memory;

namespace FileHub.Tests;

/// <summary>
/// Cross-driver contract of a directory copy that takes options: what
/// <see cref="DirectoryCopyOptions.Overwrite"/> and
/// <see cref="DirectoryCopyOptions.Progress"/> mean, and that the checks of a
/// copy without options still hold. Runs against the drivers whose backend is
/// in-process (Memory, Local).
/// </summary>
public abstract class DirectoryCopyOptionsContractTests : IDisposable
{
    protected abstract DirectoryEntry Root { get; }

    public virtual void Dispose() { }

    // Three files in three levels, 5 + 70 000 + 11 bytes, and one empty file.
    private const int LargeLength = 70_000;
    private const long TreeLength = 5 + LargeLength + 11;

    private DirectoryEntry NewTree(string name = "source")
    {
        var source = Root.CreateDirectory(name);
        source.CreateFile("a.txt", new byte[5]);
        source.CreateFile("empty.txt", Array.Empty<byte>());
        var inner = source.CreateDirectory("inner");
        inner.CreateFile("large.bin", new byte[LargeLength]);
        inner.CreateDirectory("deep").CreateFile("c.txt", new byte[11]);
        return source;
    }

    private static async Task<DirectoryEntry> Copy(bool async, DirectoryEntry source, DirectoryEntry destination, string name, DirectoryCopyOptions? options)
        => async
            ? await source.CopyToAsync(destination, name, options!)
            : source.CopyTo(destination, name, options!);

    private static void AssertTreeCopied(DirectoryEntry copy)
    {
        Assert.Equal(5, copy.OpenFile("a.txt").Length);
        Assert.Equal(0, copy.OpenFile("empty.txt").Length);
        Assert.Equal(LargeLength, copy.OpenFile("inner/large.bin").Length);
        Assert.Equal(11, copy.OpenFile("inner/deep/c.txt").Length);
    }

    // The reports of one copy: about the whole tree, never going back, and
    // ending with the two numbers equal.
    private static void AssertReportsOfTheTree(IReadOnlyList<TransferStatus> reports, long total)
    {
        Assert.NotEmpty(reports);
        long previous = -1;
        foreach (var report in reports)
        {
            Assert.Equal(total, report.TotalBytes);
            Assert.True(report.BytesTransferred > previous, $"a report went back or repeated: {report.BytesTransferred} after {previous}");
            previous = report.BytesTransferred;
        }
        Assert.Equal(total, reports[^1].BytesTransferred);
    }

    // === Overwrite ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithOptions_DuplicatesTheTree_AndKeepsTheSource(bool async)
    {
        var source = NewTree();

        var copy = await Copy(async, source, Root, "copy", new DirectoryCopyOptions());

        AssertTreeCopied(copy);
        AssertTreeCopied(Root.OpenDirectory("copy"));
        AssertTreeCopied(Root.OpenDirectory("source"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithNullOptions_CopiesWithTheDefaults(bool async)
    {
        var source = NewTree();
        Root.CreateDirectory("taken");

        var copy = await Copy(async, source, Root, "copy", options: null);
        AssertTreeCopied(copy);

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Copy(async, source, Root, "taken", options: null));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Copy_WithoutOverwrite_OntoAnExistingDirectory_Throws_AndCopiesNothing(bool async, bool withProgress)
    {
        var source = NewTree();
        Root.CreateDirectory("taken").CreateFile("kept.txt", new byte[1]);
        var progress = new RecordingProgress();
        var options = new DirectoryCopyOptions { Progress = withProgress ? progress : null };

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Copy(async, source, Root, "taken", options));

        Assert.True(Root.FileExists("taken/kept.txt"));
        Assert.False(Root.FileExists("taken/a.txt"));
        Assert.Empty(progress.Reports);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Copy_Overwriting_MergesIntoTheDirectory_AndReplacesTheSameNames(bool async, bool withProgress)
    {
        var source = NewTree();
        var taken = Root.CreateDirectory("taken");
        taken.CreateFile("kept.txt", new byte[1]);
        taken.CreateFile("a.txt", new byte[99]);
        var progress = new RecordingProgress();
        var options = new DirectoryCopyOptions { Overwrite = true, Progress = withProgress ? progress : null };

        var copy = await Copy(async, source, Root, "taken", options);

        AssertTreeCopied(copy);
        Assert.True(Root.FileExists("taken/kept.txt"));
        if (withProgress)
            AssertReportsOfTheTree(progress.Reports, TreeLength);
    }

    // === Progress ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_ReportsTheBytesOfTheWholeTree(bool async)
    {
        var source = NewTree();
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, Root, "copy", new DirectoryCopyOptions { Progress = progress });

        AssertTreeCopied(copy);
        AssertReportsOfTheTree(progress.Reports, TreeLength);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_ReportsWhileItCopies_NotOnlyAtTheEnd(bool async)
    {
        var source = NewTree();
        var progress = new RecordingProgress();

        await Copy(async, source, Root, "copy", new DirectoryCopyOptions { Progress = progress });

        Assert.Contains(progress.Reports, r => r.BytesTransferred > 0 && r.BytesTransferred < TreeLength);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_OfADirectoryWithNoBytes_ReportsZeroOfZero(bool async)
    {
        var source = Root.CreateDirectory("source");
        source.CreateDirectory("inner").CreateFile("empty.txt", Array.Empty<byte>());
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, Root, "copy", new DirectoryCopyOptions { Progress = progress });

        Assert.True(copy.FileExists("inner/empty.txt"));
        var report = Assert.Single(progress.Reports);
        Assert.Equal(0, report.BytesTransferred);
        Assert.Equal(0, report.TotalBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_IntoADirectoryOfAnotherDriver_ReportsTheWholeTree(bool async)
    {
        var source = NewTree();
        var other = new MemoryFileHub();
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, other.Root, "copy", new DirectoryCopyOptions { Progress = progress });

        AssertTreeCopied(copy);
        AssertReportsOfTheTree(progress.Reports, TreeLength);
    }

    // === The checks of a copy without options hold with them ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_WithProgress_OntoItself_Throws_AndReportsNothing(bool async)
    {
        var source = NewTree();
        var progress = new RecordingProgress();
        var options = new DirectoryCopyOptions { Overwrite = true, Progress = progress };

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Copy(async, source, Root, "source", options));

        AssertTreeCopied(Root.OpenDirectory("source"));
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
        var options = new DirectoryCopyOptions { Overwrite = true, Progress = progress };

        await Assert.ThrowsAsync<FileHubException>(() => Copy(async, source, inner, "copied", options));

        Assert.False(Root.DirectoryExists("source/inner/copied"));
        Assert.Empty(progress.Reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_ThroughAReadOnlyView_IsRefused_AsWithoutOptions(bool async)
    {
        var source = NewTree().AsReadOnly();
        var progress = new RecordingProgress();
        var options = new DirectoryCopyOptions { Progress = progress };

        var withOptions = await Record.ExceptionAsync(() => Copy(async, source, Root, "copy", options));
        var without = Record.Exception(() => source.CopyTo(Root, "copy"));

        Assert.NotNull(without);
        Assert.IsType(without.GetType(), withOptions);
        Assert.False(Root.DirectoryExists("copy"));
        Assert.Empty(progress.Reports);
    }
}
