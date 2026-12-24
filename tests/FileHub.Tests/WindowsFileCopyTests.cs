using System.Runtime.Versioning;
using FileHub.Local;

namespace FileHub.Tests;

/// <summary>
/// The <c>CopyFileEx</c> call behind every Local→Local copy on Windows: how
/// its Win32 errors, its progress routine and a cancel reach the caller.
/// </summary>
[SupportedOSPlatform("windows")]
public class WindowsFileCopyTests
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int FileExists = unchecked((int)0x80070050);

    private static string NewFile(TempDirectory temp, string name, int size)
    {
        var path = Path.Combine(temp.Path, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    [WindowsOnlyFact]
    public void Copy_ReportsTheContentAfterEachChunk()
    {
        using var temp = new TempDirectory();
        var size = FileEntry.ReadBufferSize * 3 + 5;
        var source = NewFile(temp, "a.bin", size);
        var destination = Path.Combine(temp.Path, "b.bin");
        var progress = new ReportList();

        WindowsFileCopy.Copy(source, destination, overwrite: false, progress, CancellationToken.None);

        Assert.Equal(size, new FileInfo(destination).Length);
        Assert.True(progress.Reports.Count > 1, $"expected a report per chunk, got {progress.Reports.Count}");
        Assert.All(progress.Reports, r => Assert.Equal(size, r.TotalBytes));
        Assert.Equal(progress.Reports.OrderBy(r => r.BytesTransferred), progress.Reports);
        Assert.Equal(size, progress.Reports[^1].BytesTransferred);
    }

    [WindowsOnlyFact]
    public void Copy_OfAnEmptyFile_ReportsNothing()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", 0);
        var destination = Path.Combine(temp.Path, "b.bin");
        var progress = new ReportList();

        WindowsFileCopy.Copy(source, destination, overwrite: false, progress, CancellationToken.None);

        Assert.True(File.Exists(destination));
        Assert.Empty(progress.Reports);
    }

    [WindowsOnlyFact]
    public void Copy_CanceledFromTheProgressSink_ThrowsWithTheCallersToken_AndLeavesNoDestination()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", FileEntry.ReadBufferSize * 3);
        var destination = Path.Combine(temp.Path, "b.bin");
        using var cts = new CancellationTokenSource();
        var progress = new ReportList(onReport: cts.Cancel);

        var canceled = Assert.ThrowsAny<OperationCanceledException>(
            () => WindowsFileCopy.Copy(source, destination, overwrite: false, progress, cts.Token));

        Assert.Equal(cts.Token, canceled.CancellationToken);
        Assert.Single(progress.Reports);
        Assert.False(File.Exists(destination));
    }

    [WindowsOnlyFact]
    public void Copy_WithATokenAlreadyCanceled_DoesNotTouchTheDestination()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", 10);
        var destination = Path.Combine(temp.Path, "b.bin");
        File.WriteAllText(destination, "kept");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => WindowsFileCopy.Copy(source, destination, overwrite: true, progress: null, cts.Token));

        Assert.Equal("kept", File.ReadAllText(destination));
    }

    [WindowsOnlyFact]
    public void Copy_OfAMissingSource_ThrowsFileNotFound_NamingTheSource()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "missing.bin");
        var destination = Path.Combine(temp.Path, "b.bin");

        var thrown = Assert.Throws<FileNotFoundException>(
            () => WindowsFileCopy.Copy(source, destination, overwrite: false, progress: null, CancellationToken.None));

        Assert.Equal(source, thrown.FileName);
        Assert.False(File.Exists(destination));
    }

    [WindowsOnlyFact]
    public void Copy_IntoAMissingDirectory_ThrowsDirectoryNotFound()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", 10);
        var destination = Path.Combine(temp.Path, "missing", "b.bin");

        Assert.Throws<DirectoryNotFoundException>(
            () => WindowsFileCopy.Copy(source, destination, overwrite: false, progress: null, CancellationToken.None));
    }

    [WindowsOnlyFact]
    public void Copy_OverAnExistingFile_WithoutOverwrite_ThrowsAndKeepsTheFile()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", 10);
        var destination = Path.Combine(temp.Path, "b.bin");
        File.WriteAllText(destination, "kept");

        var thrown = Assert.Throws<IOException>(
            () => WindowsFileCopy.Copy(source, destination, overwrite: false, progress: null, CancellationToken.None));

        Assert.Equal(FileExists, thrown.HResult);
        Assert.Equal("kept", File.ReadAllText(destination));
    }

    [WindowsOnlyFact]
    public void Copy_OfASourceLockedByAnotherHandle_ThrowsASharingViolation()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", 10);
        var destination = Path.Combine(temp.Path, "b.bin");

        using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var thrown = Assert.Throws<IOException>(
                () => WindowsFileCopy.Copy(source, destination, overwrite: false, progress: null, CancellationToken.None));

            Assert.Equal(SharingViolation, thrown.HResult);
        }

        Assert.False(File.Exists(destination));
    }

    [WindowsOnlyFact]
    public void Copy_OverAReadOnlyFile_ThrowsUnauthorizedAccess_AndKeepsTheFile()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", 10);
        var destination = Path.Combine(temp.Path, "b.bin");
        File.WriteAllText(destination, "kept");
        File.SetAttributes(destination, FileAttributes.ReadOnly);

        try
        {
            Assert.Throws<UnauthorizedAccessException>(
                () => WindowsFileCopy.Copy(source, destination, overwrite: true, progress: null, CancellationToken.None));

            Assert.Equal("kept", File.ReadAllText(destination));
        }
        finally
        {
            File.SetAttributes(destination, FileAttributes.Normal);
        }
    }

    [WindowsOnlyFact]
    public void Copy_OverADirectory_ThrowsIOException_AndKeepsTheDirectory()
    {
        using var temp = new TempDirectory();
        var source = NewFile(temp, "a.bin", 10);
        var destination = Path.Combine(temp.Path, "folder");
        Directory.CreateDirectory(destination);

        Assert.Throws<IOException>(
            () => WindowsFileCopy.Copy(source, destination, overwrite: true, progress: null, CancellationToken.None));

        Assert.True(Directory.Exists(destination));
    }

    // Win32 takes a plain path only up to MAX_PATH (260 characters).
    [WindowsOnlyTheory]
    [InlineData(@"C:\", @"\\?\C:\")]
    [InlineData(@"\\server\share\", @"\\?\UNC\server\share\")]
    [InlineData(@"\\?\C:\", @"\\?\C:\")]
    [InlineData(@"\\.\C:\", @"\\.\C:\")]
    public void Extended_GivesALongPathTheExtendedPrefix(string root, string expectedRoot)
    {
        var rest = string.Join("\\", Enumerable.Repeat(new string('a', 100), 3));

        Assert.Equal(expectedRoot + rest, WindowsFileCopy.Extended(root + rest));
    }

    [WindowsOnlyTheory]
    [InlineData(@"C:\folder\file.txt")]
    [InlineData(@"\\server\share\file.txt")]
    public void Extended_LeavesAShortPathAsItIs(string path)
    {
        Assert.Equal(path, WindowsFileCopy.Extended(path));
    }

    private sealed class ReportList : IProgress<TransferStatus>
    {
        private readonly Action? _onReport;

        public ReportList(Action? onReport = null) => _onReport = onReport;

        public List<TransferStatus> Reports { get; } = new();

        public void Report(TransferStatus value)
        {
            Reports.Add(value);
            _onReport?.Invoke();
        }
    }
}
