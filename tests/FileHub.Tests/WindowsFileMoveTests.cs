using System.Runtime.Versioning;
using FileHub.Local;

namespace FileHub.Tests;

/// <summary>
/// <see cref="WindowsFileMove"/> on its own: the rename inside a volume, and
/// the copy-and-delete Windows carries out across volumes.
/// </summary>
[SupportedOSPlatform("windows")]
public class WindowsFileMoveTests
{
    private const int SharingViolation = unchecked((int)0x80070020);

    [WindowsOnlyFact]
    public void Move_WithinAVolume_Renames_AndReportsTheWholeFileOnce()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.bin");
        var destination = Path.Combine(temp.Path, "b.bin");
        File.WriteAllBytes(source, new byte[FileEntry.ReadBufferSize * 2 + 5]);
        var reports = new ReportList();

        WindowsFileMove.Move(source, destination, overwrite: false, acrossVolumes: false, reports, CancellationToken.None);

        Assert.False(File.Exists(source));
        Assert.Equal(FileEntry.ReadBufferSize * 2 + 5, new FileInfo(destination).Length);
        var report = Assert.Single(reports.Items);
        Assert.Equal(FileEntry.ReadBufferSize * 2 + 5, report.BytesTransferred);
        Assert.Equal(FileEntry.ReadBufferSize * 2 + 5, report.TotalBytes);
    }

    [WindowsOnlyFact]
    public void Move_WithOverwrite_ReplacesTheDestination()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(temp.Path, "b.txt");
        File.WriteAllText(source, "new");
        File.WriteAllText(destination, "old");

        WindowsFileMove.Move(source, destination, overwrite: true, acrossVolumes: false, null, CancellationToken.None);

        Assert.False(File.Exists(source));
        Assert.Equal("new", File.ReadAllText(destination));
    }

    [WindowsOnlyFact]
    public void Move_WithoutOverwrite_OntoAnExistingFile_Throws_AndKeepsBoth()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(temp.Path, "b.txt");
        File.WriteAllText(source, "new");
        File.WriteAllText(destination, "kept");

        Assert.Throws<IOException>(
            () => WindowsFileMove.Move(source, destination, overwrite: false, acrossVolumes: false, null, CancellationToken.None));

        Assert.Equal("new", File.ReadAllText(source));
        Assert.Equal("kept", File.ReadAllText(destination));
    }

    [WindowsOnlyFact]
    public void Move_WithATokenAlreadyCanceled_ChangesNothing()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(temp.Path, "b.txt");
        File.WriteAllText(source, "data");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => WindowsFileMove.Move(source, destination, overwrite: true, acrossVolumes: false, null, cts.Token));

        Assert.Equal("data", File.ReadAllText(source));
        Assert.False(File.Exists(destination));
    }

    [WindowsOnlyFact]
    public void Move_OfAMissingSource_ThrowsFileNotFound_NamingTheSource()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "missing.txt");

        var thrown = Assert.Throws<FileNotFoundException>(
            () => WindowsFileMove.Move(source, Path.Combine(temp.Path, "b.txt"), overwrite: false, acrossVolumes: false, null, CancellationToken.None));

        Assert.Equal(source, thrown.FileName);
    }

    [SecondVolumeFact(TestPlatform.Windows)]
    public void Move_AcrossVolumes_ReportsTheContentAfterEachChunk_AndKeepsTheStreams()
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var source = Path.Combine(temp.Path, "a.bin");
        var destination = Path.Combine(other.Path, "b.bin");
        var length = FileEntry.ReadBufferSize * 2 + 5;
        File.WriteAllBytes(source, new byte[length]);
        File.WriteAllText(source + ":notes", "kept");
        var reports = new ReportList();

        WindowsFileMove.Move(source, destination, overwrite: false, acrossVolumes: true, reports, CancellationToken.None);

        Assert.False(File.Exists(source));
        Assert.Equal(length, new FileInfo(destination).Length);
        Assert.Equal("kept", File.ReadAllText(destination + ":notes"));
        Assert.True(reports.Items.Count > 1, $"expected a report per chunk, got {reports.Items.Count}");
        Assert.Equal(length, reports.Items[^1].BytesTransferred);
        Assert.All(reports.Items, report => Assert.Equal(length, report.TotalBytes));
    }

    [SecondVolumeFact(TestPlatform.Windows)]
    public void Move_AcrossVolumes_CanceledFromTheProgressSink_KeepsTheSource_AndLeavesNoDestination()
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var source = Path.Combine(temp.Path, "a.bin");
        var destination = Path.Combine(other.Path, "b.bin");
        File.WriteAllBytes(source, new byte[FileEntry.ReadBufferSize * 4]);
        using var cts = new CancellationTokenSource();
        var reports = new ReportList { OnReport = cts.Cancel };

        var thrown = Assert.ThrowsAny<OperationCanceledException>(
            () => WindowsFileMove.Move(source, destination, overwrite: false, acrossVolumes: true, reports, cts.Token));

        Assert.Equal(cts.Token, thrown.CancellationToken);
        Assert.Single(reports.Items);
        Assert.Equal(FileEntry.ReadBufferSize * 4, new FileInfo(source).Length);
        Assert.False(File.Exists(destination));
    }

    // Copy-and-delete could copy every byte and then find the source cannot
    // be deleted. Windows asks for the right to delete before it copies.
    [SecondVolumeFact(TestPlatform.Windows)]
    public void Move_AcrossVolumes_OfASourceThatCannotBeDeleted_CopiesNothing()
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var source = Path.Combine(temp.Path, "a.bin");
        var destination = Path.Combine(other.Path, "b.bin");
        File.WriteAllBytes(source, new byte[FileEntry.ReadBufferSize]);
        var reports = new ReportList();

        using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var thrown = Assert.Throws<IOException>(
                () => WindowsFileMove.Move(source, destination, overwrite: false, acrossVolumes: true, reports, CancellationToken.None));
            Assert.Equal(SharingViolation, thrown.HResult);
        }

        Assert.Empty(reports.Items);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(destination));
    }

    private sealed class ReportList : IProgress<TransferStatus>
    {
        public List<TransferStatus> Items { get; } = new();

        public Action? OnReport { get; init; }

        public void Report(TransferStatus value)
        {
            Items.Add(value);
            OnReport?.Invoke();
        }
    }
}
