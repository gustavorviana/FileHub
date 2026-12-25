using System.Runtime.Versioning;
using FileHub.Local;

namespace FileHub.Tests;

/// <summary>
/// Local moves between two volumes, where a move cannot be a rename: Windows
/// copies and deletes itself (<c>MoveFileWithProgress</c>); elsewhere the
/// system refuses and the library copies and deletes.
/// </summary>
public class LocalMoveAcrossVolumesTests
{
    private static DirectoryEntry NewRoot(TempDirectory temp) => new LocalFileHub(temp.Path).Root;

    private static async Task<FileEntry> Move(
        bool async, FileEntry file, DirectoryEntry directory, string name,
        IProgress<TransferStatus>? progress = null, bool overwrite = false)
    {
        return async
            ? await file.MoveToAsync(directory, name, progress, overwrite)
            : file.MoveTo(directory, name, progress, overwrite);
    }

    [SecondVolumeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveTo_MovesTheFile(bool async)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        file.SetText("data");
        var sourcePath = file.Path;

        var moved = await Move(async, file, NewRoot(other), "sub/b.txt");

        Assert.False(File.Exists(sourcePath));
        Assert.Equal("data", File.ReadAllText(Path.Combine(other.Path, "sub", "b.txt")));
        Assert.Equal("data", moved.ReadAllText());
    }

    [SecondVolumeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveTo_WithProgress_ReportsTheWholeFile(bool async)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("a.bin");
        var length = FileEntry.ReadBufferSize * 2 + 5;
        file.SetBytes(new byte[length]);
        var sourcePath = file.Path;
        var reports = new ReportList();

        var moved = await Move(async, file, NewRoot(other), "b.bin", reports);

        Assert.False(File.Exists(sourcePath));
        Assert.Equal(length, new FileInfo(moved.Path).Length);
        Assert.True(reports.Items.Count > 1, $"expected a report per chunk, got {reports.Items.Count}");
        Assert.Equal(length, reports.Items[^1].BytesTransferred);
        Assert.Equal(length, reports.Items[^1].TotalBytes);
    }

    [SecondVolumeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveTo_WithOverwrite_ReplacesTheDestination(bool async)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        file.SetText("new");
        var sourcePath = file.Path;
        File.WriteAllText(Path.Combine(other.Path, "b.txt"), "old");

        await Move(async, file, NewRoot(other), "b.txt", overwrite: true);

        Assert.False(File.Exists(sourcePath));
        Assert.Equal("new", File.ReadAllText(Path.Combine(other.Path, "b.txt")));
    }

    [SecondVolumeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveTo_WithoutOverwrite_OntoAnExistingFile_Throws_AndKeepsBoth(bool async)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        file.SetText("new");
        File.WriteAllText(Path.Combine(other.Path, "b.txt"), "kept");

        await Assert.ThrowsAsync<FileAlreadyExistsException>(() => Move(async, file, NewRoot(other), "b.txt"));

        Assert.Equal("new", File.ReadAllText(file.Path));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(other.Path, "b.txt")));
    }

    // The source is on the second volume because /dev/shm is small in a
    // container: the large file has to be the one that is read, not written.
#if FILEHUB_NETSTANDARD
    // On Unix this build copies with File.Copy when there is no progress
    // sink, and File.Copy runs to the end.
    [SecondVolumeTheory(TestPlatform.Windows)]
#else
    [SecondVolumeTheory]
#endif
    [InlineData(48)]
    public async Task MoveToAsync_WithoutProgress_CanceledWhileMoving_KeepsTheSource_AndLeavesNoDestination(int mebibytes)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(other).CreateFile("big.bin");
        using (var stream = new FileStream(file.Path, FileMode.Create))
            stream.SetLength(mebibytes * 1024L * 1024L);
        var root = NewRoot(temp);
        var destination = Path.Combine(temp.Path, "moved.bin");

        // The cancel races the move. A move that wins says nothing about
        // cancellation, so it is undone and the attempt repeated.
        var canceled = false;
        for (var attempt = 0; attempt < 5 && !canceled; attempt++)
        {
            using var cts = new CancellationTokenSource();
            var canceler = Task.Run(() =>
            {
                SpinWait.SpinUntil(() => File.Exists(destination), TimeSpan.FromSeconds(30));
                cts.Cancel();
            });

            try
            {
                await file.MoveToAsync(root, "moved.bin", progress: null, overwrite: false, cancellationToken: cts.Token);
                File.Move(destination, file.Path);
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }

            await canceler;
        }

        Assert.True(canceled, "the move finished before the cancel reached it, five times in a row");
        Assert.False(File.Exists(destination));
        Assert.Equal(mebibytes * 1024L * 1024L, new FileInfo(file.Path).Length);
    }

    [SecondVolumeTheory(TestPlatform.Unix)]
    [InlineData(false)]
    [InlineData(true)]
    [UnsupportedOSPlatform("windows")]
    public async Task MoveTo_KeepsThePermissionBits(bool async)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("secret.txt");
        file.SetText("data");
        File.SetUnixFileMode(file.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var moved = await Move(async, file, NewRoot(other), "secret.txt");

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(moved.Path));
    }

    [SecondVolumeTheory(TestPlatform.Windows)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MoveTo_KeepsTheAttributesAndTheAlternateDataStreams(bool async, bool withProgress)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("download.txt");
        file.SetText("data");
        var sourcePath = file.Path;
        File.WriteAllText(sourcePath + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        File.SetAttributes(sourcePath, FileAttributes.ReadOnly | FileAttributes.Hidden);

        try
        {
            var moved = await Move(async, file, NewRoot(other), "download.txt", withProgress ? new ReportList() : null);

            Assert.False(File.Exists(sourcePath));
            Assert.Equal("data", File.ReadAllText(moved.Path));
            Assert.Equal("[ZoneTransfer]\r\nZoneId=3\r\n", File.ReadAllText(moved.Path + ":Zone.Identifier"));
            var attributes = File.GetAttributes(moved.Path);
            Assert.True(attributes.HasFlag(FileAttributes.ReadOnly));
            Assert.True(attributes.HasFlag(FileAttributes.Hidden));
        }
        finally
        {
            // A read-only file would keep the temp directories from being deleted.
            foreach (var folder in new[] { temp.Path, other.Path })
                foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    // Copy-and-delete could copy every byte and then find the source cannot
    // be deleted. Windows asks for the right to delete before it copies.
    [SecondVolumeTheory(TestPlatform.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveTo_OfASourceThatCannotBeDeleted_Fails_AndCopiesNothing(bool async)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("a.txt");
        file.SetText("data");

        using (new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var thrown = await Assert.ThrowsAsync<FileHubException>(() => Move(async, file, NewRoot(other), "b.txt"));
            Assert.IsNotType<PartialMoveException>(thrown);
        }

        Assert.True(File.Exists(file.Path));
        Assert.False(File.Exists(Path.Combine(other.Path, "b.txt")));
    }

    private sealed class ReportList : IProgress<TransferStatus>
    {
        public List<TransferStatus> Items { get; } = new();

        public void Report(TransferStatus value) => Items.Add(value);
    }
}
