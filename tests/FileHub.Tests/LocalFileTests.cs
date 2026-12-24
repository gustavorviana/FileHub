using FileHub.Local;
using System.Text;

namespace FileHub.Tests;

public class LocalFileTests
{
    private static DirectoryEntry NewRoot(TempDirectory temp) =>
        new LocalFileHub(temp.Path).Root;

    [Fact]
    public void SetText_ReadAllText_Roundtrip()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");

        file.SetText("hello");

        Assert.Equal("hello", file.ReadAllText());
    }

    [Fact]
    public void SetBytes_ReadAllBytes_Roundtrip()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.bin");
        var payload = new byte[] { 1, 2, 3 };

        file.SetBytes(payload);

        Assert.Equal(payload, file.ReadAllBytes());
    }

    [Fact]
    public void Length_ReflectsFileSize()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.bin");

        file.SetBytes(new byte[] { 1, 2, 3, 4 });

        Assert.Equal(4, file.Length);
    }

    [Fact]
    public void Extension_ReturnsExtension()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        Assert.Equal(".txt", root.CreateFile("a.txt").Extension);
        Assert.Equal("", root.CreateFile("NoExt").Extension);
    }

    [Fact]
    public void Path_IncludesParentPath()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        Assert.Equal(Path.Combine(temp.Path, "a.txt"), file.Path);
    }

    [Fact]
    public void CopyTo_SameDirectory_CreatesCopy()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");

        var copy = file.CopyTo("b.txt");

        Assert.Equal("data", copy.ReadAllText());
        Assert.True(File.Exists(Path.Combine(temp.Path, "a.txt")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "b.txt")));
    }

    [Fact]
    public void CopyTo_OtherDirectory_Works()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");
        var sub = root.CreateDirectory("sub");

        var copy = file.CopyTo(sub, "a_copy.txt");

        Assert.Equal("data", copy.ReadAllText());
        Assert.True(File.Exists(Path.Combine(temp.Path, "sub", "a_copy.txt")));
    }

    [Fact]
    public void Rename_ChangesFileNameOnDisk()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("keep");

        file.Rename("b.txt");

        Assert.False(File.Exists(Path.Combine(temp.Path, "a.txt")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "b.txt")));
        Assert.Equal("keep", file.ReadAllText());
    }

    [Fact]
    public void Rename_InvalidName_Throws()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        Assert.Throws<ArgumentException>(() => file.Rename(""));
    }

    [Fact]
    public void Rename_ToExistingName_ThrowsAndKeepsBoth()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("a");
        root.CreateFile("b.txt").SetText("b");

        Assert.Throws<FileAlreadyExistsException>(() => file.Rename("b.txt"));
        // Never overwrites — both survive untouched.
        Assert.Equal("a", root.OpenFile("a.txt").ReadAllText());
        Assert.Equal("b", root.OpenFile("b.txt").ReadAllText());
    }

    [Fact]
    public void MoveTo_MovesFile()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("x");
        var dst = root.CreateDirectory("dst");

        var moved = file.MoveTo(dst, "moved.txt");

        Assert.False(File.Exists(Path.Combine(temp.Path, "a.txt")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "dst", "moved.txt")));
        Assert.Equal("x", moved.ReadAllText());
    }

    [Fact]
    public void Delete_RemovesFileFromDisk()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");

        file.Delete();

        Assert.False(File.Exists(Path.Combine(temp.Path, "a.txt")));
        Assert.False(file.Exists());
    }

    [Fact]
    public void CreationTimeUtc_IsPopulated()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        Assert.True(file.CreationTimeUtc > new DateTime(2000, 1, 1));
    }

    [Fact]
    public async Task ReadAllTextAsync_Works()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        file.SetText("async");

        Assert.Equal("async", await file.ReadAllTextAsync());
    }

    [Fact]
    public async Task SetTextAsync_Works()
    {
        using var temp = new TempDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");

        await file.SetTextAsync("written", Encoding.UTF8);

        Assert.Equal("written", file.ReadAllText());
    }

    [Fact]
    public async Task DeleteAsync_Works()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");

        await file.DeleteAsync();

        Assert.False(file.Exists());
    }

    // === Public constructor ===

    [Fact]
    public void PublicConstructor_CreatesReferenceWithoutTouchingDisk()
    {
        using var temp = new TempDirectory();
        var root = (LocalDirectory)new LocalFileHub(temp.Path).Root;

        var file = new LocalFile(root, "a.txt");

        Assert.Equal("a.txt", file.Name);
        Assert.Same(root, file.Parent);
        Assert.False(file.Exists());
        Assert.False(File.Exists(Path.Combine(temp.Path, "a.txt")));
    }

    [Fact]
    public void PublicConstructor_CanWriteAndReadBack()
    {
        using var temp = new TempDirectory();
        var root = (LocalDirectory)new LocalFileHub(temp.Path).Root;

        var file = new LocalFile(root, "hello.txt");
        file.SetText("hi");

        Assert.True(file.Exists());
        Assert.Equal("hi", file.ReadAllText());
    }

    [Fact]
    public void PublicConstructor_NullDirectory_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new LocalFile(null!, "a.txt"));
    }

    [Fact]
    public void PublicConstructor_InvalidName_Throws()
    {
        using var temp = new TempDirectory();
        var root = (LocalDirectory)new LocalFileHub(temp.Path).Root;

        Assert.Throws<ArgumentException>(() => new LocalFile(root, ""));
        Assert.Throws<ArgumentException>(() => new LocalFile(root, ".."));
        Assert.Throws<ArgumentException>(() => new LocalFile(root, "a/b.txt"));
    }

    // === Nested target names (path/leaf) ===

    [Fact]
    public void Rename_NestedName_Throws()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");

        Assert.Throws<ArgumentException>(() => file.Rename("sub/deep/b.txt"));

        Assert.True(File.Exists(Path.Combine(temp.Path, "a.txt")));   // source untouched
    }

    [Fact]
    public void Rename_NestedNameBackslash_Throws()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("x");

        Assert.Throws<ArgumentException>(() => file.Rename(@"sub\b.txt"));

        Assert.True(File.Exists(Path.Combine(temp.Path, "a.txt")));
    }

    [Fact]
    public void CopyTo_NestedName_CreatesIntermediateDirs()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");

        var copy = file.CopyTo(root, "x/y/z.txt");

        Assert.Equal("z.txt", copy.Name);
        Assert.Equal("data", copy.ReadAllText());
        Assert.True(File.Exists(Path.Combine(temp.Path, "a.txt")));            // source kept
        Assert.True(File.Exists(Path.Combine(temp.Path, "x", "y", "z.txt")));
    }

    [Fact]
    public void MoveTo_NestedName_CreatesIntermediateDirs()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");
        var dst = root.CreateDirectory("dst");

        var moved = file.MoveTo(dst, "x/y/z.txt");

        Assert.Equal("data", moved.ReadAllText());
        Assert.True(File.Exists(Path.Combine(temp.Path, "dst", "x", "y", "z.txt")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "a.txt")));
    }

    [Fact]
    public void Rename_WithSeparator_Throws()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("new");
        root.CreateFile("sub/b.txt").SetText("old");

        Assert.Throws<ArgumentException>(() => file.Rename("sub/b.txt"));
        Assert.Equal("old", root.OpenFile("sub/b.txt").ReadAllText());
        Assert.True(File.Exists(Path.Combine(temp.Path, "a.txt")));
    }

    // === Progress reporting ===

    // Larger than the 80 KB copy-loop buffer so a streamed copy yields more
    // than one progress report.
    private static byte[] Payload(int size)
    {
        var data = new byte[size];
        for (var i = 0; i < size; i++) data[i] = (byte)i;
        return data;
    }

    // Synchronous collector — the driver calls Report() inline on the copy
    // loop, so reads are deterministic (unlike Progress<T>, which posts async).
    private sealed class ProgressCollector : IProgress<TransferStatus>
    {
        public List<TransferStatus> Reports { get; } = new();
        public void Report(TransferStatus value) => Reports.Add(value);
    }

    [Fact]
    public void CopyTo_ReportsGranularProgress()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.bin");
        var payload = Payload(FileEntry.ReadBufferSize * 2 + 1);
        file.SetBytes(payload);
        var progress = new ProgressCollector();

        var copy = file.CopyTo(root, "b.bin", progress);

        Assert.Equal(payload, copy.ReadAllBytes());
        Assert.True(progress.Reports.Count > 1, $"expected granular progress, got {progress.Reports.Count} report(s)");
        Assert.Equal(payload.Length, progress.Reports[^1].BytesTransferred);
        Assert.Equal(payload.Length, progress.Reports[^1].TotalBytes);
    }

    [Fact]
    public void MoveTo_ReportsGranularProgress()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.bin");
        var payload = Payload(FileEntry.ReadBufferSize * 2 + 1);
        file.SetBytes(payload);
        var dst = root.CreateDirectory("dst");
        var progress = new ProgressCollector();

        var moved = file.MoveTo(dst, "moved.bin", progress);

        Assert.Equal(payload, moved.ReadAllBytes());
        Assert.False(File.Exists(Path.Combine(temp.Path, "a.bin")));
        Assert.True(progress.Reports.Count > 1, $"expected granular progress, got {progress.Reports.Count} report(s)");
        Assert.Equal(payload.Length, progress.Reports[^1].BytesTransferred);
    }

    // === Overwrite ===

    [Fact]
    public void CopyTo_DefaultOverwrite_ThrowsWhenDestinationExists()
    {
        // Default overwrite is false (BCL File.Copy parity) — an existing
        // destination must not be clobbered when the flag is omitted.
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var src = root.CreateFile("a.txt");
        src.SetText("new");
        root.CreateFile("b.txt").SetText("old");

        Assert.Throws<FileAlreadyExistsException>(() => src.CopyTo(root, "b.txt"));
        Assert.Equal("old", root.OpenFile("b.txt").ReadAllText());
    }

    [Fact]
    public void CopyTo_OverwriteTrue_ReplacesExisting()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var src = root.CreateFile("a.txt");
        src.SetText("new");
        root.CreateFile("b.txt").SetText("old");

        var copy = src.CopyTo(root, "b.txt", progress: null, overwrite: true);

        Assert.Equal("new", copy.ReadAllText());
    }

    [Fact]
    public void CopyTo_OverwriteFalse_ThrowsWhenDestinationExists()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var src = root.CreateFile("a.txt");
        src.SetText("new");
        root.CreateFile("b.txt").SetText("old");

        var ex = Assert.Throws<FileAlreadyExistsException>(() => src.CopyTo(root, "b.txt", progress: null, overwrite: false));
        // Source untouched, destination preserved.
        Assert.Equal("old", root.OpenFile("b.txt").ReadAllText());
        Assert.Contains("b.txt", ex.DestinationPath);
    }

    [Fact]
    public void CopyTo_OverwriteFalse_SucceedsWhenDestinationAbsent()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var src = root.CreateFile("a.txt");
        src.SetText("data");

        var copy = src.CopyTo(root, "b.txt", progress: null, overwrite: false);

        Assert.Equal("data", copy.ReadAllText());
    }

    [Fact]
    public void MoveTo_OverwriteFalse_ThrowsAndKeepsSource()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var src = root.CreateFile("a.txt");
        src.SetText("new");
        var dst = root.CreateDirectory("dst");
        dst.CreateFile("a.txt").SetText("old");

        Assert.Throws<FileAlreadyExistsException>(() => src.MoveTo(dst, "a.txt", progress: null, overwrite: false));
        // Move aborted before delete — source still there.
        Assert.True(File.Exists(Path.Combine(temp.Path, "a.txt")));
        Assert.Equal("old", dst.OpenFile("a.txt").ReadAllText());
    }

    [Fact]
    public void MoveTo_OntoExistingDirectory_ThrowsEvenWhenOverwrite_AndKeepsDirectory()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var src = root.CreateFile("a.txt");
        src.SetText("data");
        // "target" is a populated directory. A file must never replace it,
        // even with overwrite:true — mirrors System.IO.File.Move.
        var target = root.CreateDirectory("target");
        target.CreateFile("keep.txt").SetText("keep");

        Assert.Throws<FileHubException>(() => src.MoveTo(root, "target", progress: null, overwrite: true));

        // Directory and its contents survive; the source file is untouched.
        Assert.True(root.DirectoryExists("target"));
        Assert.Equal("keep", root.OpenFile("target/keep.txt").ReadAllText());
        Assert.True(root.FileExists("a.txt"));
    }

    [Fact]
    public async Task CopyToAsync_OverwriteFalse_ThrowsWhenDestinationExists()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var src = root.CreateFile("a.txt");
        src.SetText("new");
        root.CreateFile("b.txt").SetText("old");

        await Assert.ThrowsAsync<FileAlreadyExistsException>(
            () => src.CopyToAsync(root, "b.txt", progress: null, overwrite: false));
        Assert.Equal("old", root.OpenFile("b.txt").ReadAllText());
    }

    // === Async copy / move: Local pipeline ===

    [Fact]
    public void CopyTo_NestedOntoItself_OverwriteTrue_Throws_AndKeepsFile()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("sub/a.txt");
        file.SetText("keep");

        Assert.Throws<FileAlreadyExistsException>(() => file.CopyTo(root, "sub/a.txt", overwrite: true));

        Assert.Equal("keep", root.OpenFile("sub/a.txt").ReadAllText());
    }

    [Fact]
    public async Task CopyToAsync_NestedOntoItself_OverwriteTrue_Throws_AndKeepsFile()
    {
        // A nested name can still resolve to the source itself.
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("sub/a.txt");
        file.SetText("keep");

        await Assert.ThrowsAsync<FileAlreadyExistsException>(
            () => file.CopyToAsync(root, "sub/a.txt", progress: null, overwrite: true));

        Assert.Equal("keep", root.OpenFile("sub/a.txt").ReadAllText());
    }

    [Fact]
    public void CopyTo_OverwriteOntoDirectory_Throws_AndKeepsDirectory()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        root.CreateDirectory("d");

        Assert.Throws<FileHubException>(() => file.CopyTo(root, "d", overwrite: true));

        Assert.True(root.DirectoryExists("d"));
    }

    [Fact]
    public async Task CopyToAsync_OverwriteOntoDirectory_Throws_AndKeepsDirectory()
    {
        // A file must never replace a directory, not even an empty one.
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        root.CreateDirectory("d");

        await Assert.ThrowsAsync<FileHubException>(() => file.CopyToAsync(root, "d", progress: null, overwrite: true));

        Assert.True(root.DirectoryExists("d"));
    }

    [Fact]
    public async Task CopyToAsync_CanceledBetweenChunks_LeavesNoPartialDestination()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.bin");
        var payload = Payload(FileEntry.ReadBufferSize * 2 + 1);
        file.SetBytes(payload);
        using var cts = new CancellationTokenSource();
        var progress = new CancelOnFirstReport(cts);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => file.CopyToAsync(root, "b.bin", progress, overwrite: false, cancellationToken: cts.Token));

        // The token was observed before the second chunk.
        Assert.Equal(1, progress.Reports);
        Assert.False(root.FileExists("b.bin"));
        Assert.Equal(payload, file.ReadAllBytes());
    }

    [Fact]
    public async Task CopyToAsync_MissingSource_LeavesNoDestination()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.Delete();

        await Assert.ThrowsAsync<FileHubException>(() => file.CopyToAsync(root, "b.txt"));

        Assert.False(root.FileExists("b.txt"));
    }

    [Fact]
    public void CopyTo_MissingSource_LeavesNoDestination()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.Delete();

        Assert.Throws<FileHubException>(() => file.CopyTo(root, "b.txt"));

        Assert.False(root.FileExists("b.txt"));
    }

    [Fact]
    public void CopyTo_PreservesLastWriteTime()
    {
        // Sync and async copies share the same stream pipeline.
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");
        var stamp = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file.Path, stamp);

        var copy = file.CopyTo(root, "b.txt");

        Assert.Equal(stamp, copy.LastWriteTimeUtc);
        Assert.Equal("data", copy.ReadAllText());
    }

    [Fact]
    public async Task CopyToAsync_PreservesLastWriteTime()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");
        var stamp = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file.Path, stamp);

        var copy = await file.CopyToAsync(root, "b.txt");

        Assert.Equal(stamp, copy.LastWriteTimeUtc);
        Assert.Equal("data", copy.ReadAllText());
    }

    [Fact]
    public async Task MoveToAsync_WithProgress_StreamsAndRemovesSource()
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.bin");
        var payload = Payload(FileEntry.ReadBufferSize * 2 + 1);
        file.SetBytes(payload);
        var progress = new ProgressCollector();

        var moved = await file.MoveToAsync(root, "sub/b.bin", progress);

        Assert.False(root.FileExists("a.bin"));
        Assert.Equal(payload, moved.ReadAllBytes());
        Assert.Equal(3, progress.Reports.Count);
        Assert.Equal(payload.Length, progress.Reports[^1].BytesTransferred);
    }

    // === Copy destination holds no buffered tail ===
    // A chunk reported as transferred must already be in the destination
    // file: whatever a buffered destination still held would only be written
    // when it is closed — and netstandard2.0 can only close synchronously.

    [Theory]
    [InlineData(10)]                              // smaller than any stream buffer
    [InlineData(FileEntry.ReadBufferSize + 10)]   // one full chunk plus a short tail
    public async Task CopyToAsync_ReportedBytesAreAlreadyInTheDestination(int size)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.bin");
        file.SetBytes(Payload(size));
        var progress = new DestinationLengthCollector(Path.Combine(temp.Path, "b.bin"));

        var copy = await file.CopyToAsync(root, "b.bin", progress);

        Assert.NotEmpty(progress.Reports);
        Assert.All(progress.Reports, r => Assert.Equal(r.Reported, r.InDestination));
        Assert.Equal(size, progress.Reports[^1].InDestination);
        Assert.Equal(size, copy.Length);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(FileEntry.ReadBufferSize + 10)]
    public void CopyTo_ReportedBytesAreAlreadyInTheDestination(int size)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.bin");
        file.SetBytes(Payload(size));
        var progress = new DestinationLengthCollector(Path.Combine(temp.Path, "b.bin"));

        var copy = file.CopyTo(root, "b.bin", progress);

        Assert.NotEmpty(progress.Reports);
        Assert.All(progress.Reports, r => Assert.Equal(r.Reported, r.InDestination));
        Assert.Equal(size, progress.Reports[^1].InDestination);
        Assert.Equal(size, copy.Length);
    }

    // Report() runs inline on the copy loop, while the destination is still
    // open, so each entry pairs the bytes reported with the bytes on disk.
    private sealed class DestinationLengthCollector : IProgress<TransferStatus>
    {
        private readonly string _destinationPath;

        public DestinationLengthCollector(string destinationPath) => _destinationPath = destinationPath;

        public List<(long Reported, long InDestination)> Reports { get; } = new();

        public void Report(TransferStatus value)
            => Reports.Add((value.BytesTransferred, new FileInfo(_destinationPath).Length));
    }

    private sealed class CancelOnFirstReport : IProgress<TransferStatus>
    {
        private readonly CancellationTokenSource _cts;
        public int Reports { get; private set; }
        public CancelOnFirstReport(CancellationTokenSource cts) => _cts = cts;

        public void Report(TransferStatus value)
        {
            Reports++;
            _cts.Cancel();
        }
    }
}
