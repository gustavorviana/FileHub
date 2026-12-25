using FileHub.Local;
using FileHub.Memory;

namespace FileHub.Tests;

/// <summary>
/// The directory copy that takes options, as far as it is the Local
/// driver's own: what the files of the copy carry
/// (<see cref="LocalDirectoryCopyOptions.Metadata"/>) and who decides it, and
/// the progress of a copy whose files change or that is canceled on the way.
/// </summary>
public class LocalDirectoryCopyOptionsTests
{
    private static readonly DateTime Written = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private static DirectoryEntry NewRoot(TempDirectory temp, CopyMetadata? hubChoice = null)
        => new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = hubChoice }).Root;

    // source/a.txt and source/inner/b.txt, both last written long ago.
    private static DirectoryEntry NewTree(DirectoryEntry root)
    {
        var source = root.CreateDirectory("source");
        NewFile(source, "a.txt");
        NewFile(source.CreateDirectory("inner"), "b.txt");
        return source;
    }

    private static void NewFile(DirectoryEntry directory, string name)
    {
        var file = directory.CreateFile(name);
        file.SetText("data");
        File.SetLastWriteTimeUtc(file.Path, Written);
    }

    private static async Task<DirectoryEntry> Copy(bool async, DirectoryEntry source, DirectoryEntry destination, string name, DirectoryCopyOptions options)
        => async
            ? await source.CopyToAsync(destination, name, options)
            : source.CopyTo(destination, name, options);

    private static void AssertWriteTimesKept(bool kept, DirectoryEntry copy)
    {
        foreach (var path in new[] { Path.Combine(copy.Path, "a.txt"), Path.Combine(copy.Path, "inner", "b.txt") })
        {
            Assert.Equal("data", File.ReadAllText(path));
            var actual = File.GetLastWriteTimeUtc(path);
            if (kept)
                Assert.Equal(Written, actual);
            else
                Assert.True(actual > Written.AddYears(1), $"\"{path}\" has the write time of its source: {actual:O}");
        }
    }

    // === What the files carry, and who decides ===

    [MetadataChoiceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCallsChoice_AppliesToEveryFileOfTheTree(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var source = NewTree(root);

        var none = await Copy(async, source, root, "none", new LocalDirectoryCopyOptions { Metadata = CopyMetadata.None });
        var timestamps = await Copy(async, source, root, "timestamps", new LocalDirectoryCopyOptions { Metadata = CopyMetadata.Timestamps });

        AssertWriteTimesKept(false, none);
        AssertWriteTimesKept(true, timestamps);
    }

    [MetadataChoiceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCallsChoice_WinsOverTheHubs(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp, hubChoice: CopyMetadata.None);
        var source = NewTree(root);

        var copy = await Copy(async, source, root, "copy", new LocalDirectoryCopyOptions { Metadata = CopyMetadata.Timestamps });

        AssertWriteTimesKept(true, copy);
    }

    [MetadataChoiceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAChoiceInTheCall_TheHubsApplies(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp, hubChoice: CopyMetadata.None);
        var source = NewTree(root);

        var local = await Copy(async, source, root, "local", new LocalDirectoryCopyOptions { Progress = new RecordingProgress() });
        var plain = await Copy(async, source, root, "plain", new DirectoryCopyOptions());

        AssertWriteTimesKept(false, local);
        AssertWriteTimesKept(false, plain);
    }

    [MetadataChoiceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheChoice_AppliesWithProgressToo(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var source = NewTree(root);
        var progress = new RecordingProgress();

        var copy = await Copy(async, source, root, "copy", new LocalDirectoryCopyOptions { Metadata = CopyMetadata.None, Progress = progress });

        AssertWriteTimesKept(false, copy);
        Assert.Equal(8, progress.Reports[^1].BytesTransferred);
        Assert.Equal(8, progress.Reports[^1].TotalBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnknownChoice_IsRefused_BeforeAnythingChanges(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var source = NewTree(root);
        var progress = new RecordingProgress();
        var options = new LocalDirectoryCopyOptions { Metadata = (CopyMetadata)64, Progress = progress };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Copy(async, source, root, "copy", options));

        Assert.False(Directory.Exists(Path.Combine(temp.Path, "copy")));
        Assert.Empty(progress.Reports);
    }

#if FILEHUB_NETSTANDARD
    // This build cannot read or set Unix permission bits, so outside Windows
    // it cannot promise what a copy carries, and says so instead of guessing.
    [UnixOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutsideWindows_ThisBuildRefusesAChoice_BeforeAnythingChanges(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var source = NewTree(root);
        var options = new LocalDirectoryCopyOptions { Metadata = CopyMetadata.Timestamps };

        await Assert.ThrowsAsync<NotSupportedException>(() => Copy(async, source, root, "copy", options));

        Assert.False(Directory.Exists(Path.Combine(temp.Path, "copy")));
    }
#endif

    // === Other drivers ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IntoAnotherDriver_TheLocalChoiceIsIgnored(bool async)
    {
        using var temp = new TempDirectory();
        var source = NewTree(NewRoot(temp));
        var memory = new MemoryFileHub();
        var progress = new RecordingProgress();
        var options = new LocalDirectoryCopyOptions { Metadata = CopyMetadata.All, Progress = progress };

        var copy = await Copy(async, source, memory.Root, "copy", options);

        Assert.Equal("data", copy.OpenFile("inner/b.txt").ReadAllText());
        Assert.Equal(8, progress.Reports[^1].BytesTransferred);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FromAnotherDriver_TheLocalChoiceIsIgnored(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var memory = new MemoryFileHub();
        var source = memory.Root.CreateDirectory("source");
        source.CreateDirectory("inner").CreateFile("b.txt").SetText("data");
        var options = new LocalDirectoryCopyOptions { Metadata = CopyMetadata.All, Overwrite = true };

        var copy = await Copy(async, source, root, "copy", options);

        Assert.Equal("data", File.ReadAllText(Path.Combine(copy.Path, "inner", "b.txt")));
    }

    // === Progress of a tree that does not stand still ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Progress_WhenAFileGrowsDuringTheCopy_StillEndsWithTheTwoNumbersEqual(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var source = root.CreateDirectory("source");
        var firstLength = FileEntry.ReadBufferSize * 2;
        source.CreateFile("a.bin", new byte[firstLength]);
        var last = source.CreateFile("z.bin", new byte[10]);
        var grown = false;
        var progress = new RecordingProgress
        {
            // Runs inside the copy of a.bin: z.bin, still to be copied, grows.
            OnReport = _ =>
            {
                if (grown) return;
                grown = true;
                File.AppendAllText(last.Path, new string('x', 1000));
            },
        };

        var copy = await Copy(async, source, root, "copy", new DirectoryCopyOptions { Progress = progress });

        var copied = firstLength + 1010;
        Assert.Equal(1010, new FileInfo(Path.Combine(copy.Path, "z.bin")).Length);
        Assert.Equal(firstLength + 10, progress.Reports[0].TotalBytes);
        Assert.All(progress.Reports, r => Assert.True(r.BytesTransferred <= r.TotalBytes, $"{r.BytesTransferred} of {r.TotalBytes}"));
        Assert.Equal(copied, progress.Reports[^1].BytesTransferred);
        Assert.Equal(copied, progress.Reports[^1].TotalBytes);
    }

    [Fact]
    public async Task CopyAsync_CanceledOnTheWay_Stops_AndDoesNotReportTheEnd()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var source = root.CreateDirectory("source");
        var total = FileEntry.ReadBufferSize * 8 + 10;
        source.CreateFile("a.bin", new byte[FileEntry.ReadBufferSize * 8]);
        source.CreateFile("z.bin", new byte[10]);
        using var cancel = new CancellationTokenSource();
        var progress = new RecordingProgress { OnReport = _ => cancel.Cancel() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.CopyToAsync(root, "copy", new DirectoryCopyOptions { Progress = progress }, cancel.Token));

        Assert.NotEmpty(progress.Reports);
        Assert.DoesNotContain(progress.Reports, r => r.BytesTransferred == total);
        Assert.False(File.Exists(Path.Combine(temp.Path, "copy", "z.bin")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "copy", "a.bin")));
    }

    // The copy leaves links out, so the total must leave them out too.
    [UnixOnlyFact]
    public void Progress_DoesNotCountTheLinksTheCopyLeavesOut()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var outside = root.CreateFile("outside.bin", new byte[5000]);
        var source = root.CreateDirectory("source");
        source.CreateFile("a.bin", new byte[100]);
        File.CreateSymbolicLink(Path.Combine(source.Path, "link.bin"), outside.Path);
        Directory.CreateSymbolicLink(Path.Combine(source.Path, "linked"), temp.Path);
        var progress = new RecordingProgress();

        var copy = source.CopyTo(root, "copy", new DirectoryCopyOptions { Progress = progress });

        Assert.False(File.Exists(Path.Combine(copy.Path, "link.bin")));
        Assert.All(progress.Reports, r => Assert.Equal(100, r.TotalBytes));
        Assert.Equal(100, progress.Reports[^1].BytesTransferred);
    }
}
