using System.Diagnostics;
using System.Runtime.Versioning;
using FileHub.Local;

namespace FileHub.Tests;

/// <summary>
/// What a Local→Local copy carries besides the bytes, as <c>File.Copy</c>
/// does: the Unix permission bits and the Windows attributes. Without them a
/// copy silently becomes more visible than its source. On Windows the copy
/// also carries the file's alternate data streams, on macOS its extended
/// attributes and access control list.
/// </summary>
public class LocalCopyTraitsTests
{
    public enum CopyKind
    {
        Sync,
        SyncWithProgress,
        Async,
        AsyncWithProgress,
    }

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode EveryoneReadWrite =
        UnixFileMode.UserRead | UnixFileMode.UserWrite
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    private static DirectoryEntry NewRoot(TempDirectory temp) => new LocalFileHub(temp.Path).Root;

    private static async Task<FileEntry> Copy(
        CopyKind kind, FileEntry file, DirectoryEntry directory, string name,
        bool overwrite = false, IProgress<TransferStatus>? progress = null)
    {
        switch (kind)
        {
            case CopyKind.Sync:
                return file.CopyTo(directory, name, overwrite: overwrite);
            case CopyKind.SyncWithProgress:
                return file.CopyTo(directory, name, progress ?? new IgnoredProgress(), overwrite);
            case CopyKind.Async:
                return await file.CopyToAsync(directory, name, overwrite: overwrite);
            default:
                return await file.CopyToAsync(directory, name, progress ?? new IgnoredProgress(), overwrite);
        }
    }

    // === Unix permission bits ===
    // netstandard2.0 has no API for them: that build is checked where
    // File.Copy does the copy.

    [UnixOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
#if !FILEHUB_NETSTANDARD
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.AsyncWithProgress)]
#endif
    [UnsupportedOSPlatform("windows")]
    public async Task Copy_KeepsThePermissionBits(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var modes = new[]
        {
            OwnerOnly,                                              // 0600
            UnixFileMode.UserRead,                                  // 0400
            OwnerOnly | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, // 0750
            EveryoneReadWrite,                                      // 0666: wider than the usual umask lets a new file be
        };

        for (var i = 0; i < modes.Length; i++)
        {
            var file = root.CreateFile($"source-{i}.txt");
            file.SetText("data");
            File.SetUnixFileMode(file.Path, modes[i]);

            var copy = await Copy(kind, file, root, $"copy-{i}.txt");

            Assert.Equal(modes[i], File.GetUnixFileMode(copy.Path));
            Assert.Equal("data", File.ReadAllText(copy.Path));
        }
    }

    [UnixOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
#if !FILEHUB_NETSTANDARD
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.AsyncWithProgress)]
#endif
    [UnsupportedOSPlatform("windows")]
    public async Task Copy_Overwriting_GivesTheDestinationTheSourcePermissionBits(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.txt");
        file.SetText("secret");
        File.SetUnixFileMode(file.Path, OwnerOnly);
        var existing = root.CreateFile("copy.txt");
        existing.SetText("old");
        File.SetUnixFileMode(existing.Path, EveryoneReadWrite);

        var copy = await Copy(kind, file, root, "copy.txt", overwrite: true);

        Assert.Equal(OwnerOnly, File.GetUnixFileMode(copy.Path));
        Assert.Equal("secret", File.ReadAllText(copy.Path));
    }

    [UnixOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    [UnsupportedOSPlatform("windows")]
    public async Task DirectoryCopy_KeepsThePermissionBitsOfItsFiles(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var directory = root.CreateDirectory("source");
        var file = directory.CreateFile("secret.txt");
        file.SetText("secret");
        File.SetUnixFileMode(file.Path, OwnerOnly);

        var copy = async
            ? await directory.CopyToAsync(root, "copy")
            : directory.CopyTo(root, "copy");

        Assert.Equal(OwnerOnly, File.GetUnixFileMode(Path.Combine(copy.Path, "secret.txt")));
    }

#if !FILEHUB_NETSTANDARD
    // The bits must be in place before the content is: a copy that fixed them
    // only at the end would expose the bytes while it runs.
    [UnixOnlyTheory]
    [InlineData(CopyKind.SyncWithProgress, false)]
    [InlineData(CopyKind.AsyncWithProgress, false)]
    [InlineData(CopyKind.SyncWithProgress, true)]
    [InlineData(CopyKind.AsyncWithProgress, true)]
    [UnsupportedOSPlatform("windows")]
    public async Task Copy_HasThePermissionBitsWhileTheBytesAreBeingWritten(CopyKind kind, bool overwrite)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.bin");
        file.SetBytes(new byte[FileEntry.ReadBufferSize + 10]);
        File.SetUnixFileMode(file.Path, OwnerOnly);
        if (overwrite)
        {
            var existing = root.CreateFile("copy.bin");
            File.SetUnixFileMode(existing.Path, EveryoneReadWrite);
        }
        var progress = new ModeCollector(Path.Combine(temp.Path, "copy.bin"));

        await Copy(kind, file, root, "copy.bin", overwrite, progress);

        Assert.NotEmpty(progress.Modes);
        Assert.All(progress.Modes, mode => Assert.Equal(OwnerOnly, mode));
    }
#endif

    // === Windows attributes ===

    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_KeepsTheAttributes(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.txt");
        file.SetText("data");
        var stamp = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file.Path, stamp);
        File.SetAttributes(file.Path, FileAttributes.ReadOnly | FileAttributes.Hidden);

        try
        {
            var copy = await Copy(kind, file, root, "copy.txt");

            // The source lost Archive above; a copy is marked for archiving
            // all the same, as File.Copy marks it.
            const FileAttributes watched = FileAttributes.ReadOnly | FileAttributes.Hidden
                | FileAttributes.System | FileAttributes.Archive;
            Assert.Equal(
                FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive,
                File.GetAttributes(copy.Path) & watched);
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(copy.Path));
            Assert.Equal("data", File.ReadAllText(copy.Path));
        }
        finally
        {
            ClearAttributes(temp);
        }
    }

    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_OfAnOrdinaryFile_AddsNoAttributes(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.txt");
        file.SetText("data");

        var copy = await Copy(kind, file, root, "copy.txt");

        var attributes = File.GetAttributes(copy.Path);
        Assert.False(attributes.HasFlag(FileAttributes.ReadOnly), $"Unexpected ReadOnly: {attributes}");
        Assert.False(attributes.HasFlag(FileAttributes.Hidden), $"Unexpected Hidden: {attributes}");
    }

    [WindowsOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryCopy_KeepsTheAttributesOfItsFiles(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var directory = root.CreateDirectory("source");
        var file = directory.CreateFile("hidden.txt");
        file.SetText("data");
        File.SetAttributes(file.Path, FileAttributes.Hidden);

        try
        {
            var copy = async
                ? await directory.CopyToAsync(root, "copy")
                : directory.CopyTo(root, "copy");

            var attributes = File.GetAttributes(Path.Combine(copy.Path, "hidden.txt"));
            Assert.True(attributes.HasFlag(FileAttributes.Hidden), $"Hidden missing: {attributes}");
        }
        finally
        {
            ClearAttributes(temp);
        }
    }

    // File.Copy does not carry NotContentIndexed: a new file takes it from
    // the directory it lands in.
    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_LeavesContentIndexingToTheDestinationDirectory(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.txt");
        file.SetText("data");
        File.SetAttributes(file.Path, FileAttributes.Archive);
        var unindexed = root.CreateDirectory("unindexed");
        File.SetAttributes(unindexed.Path, File.GetAttributes(unindexed.Path) | FileAttributes.NotContentIndexed);

        var copy = await Copy(kind, file, unindexed, "copy.txt");

        var attributes = File.GetAttributes(copy.Path);
        Assert.True(attributes.HasFlag(FileAttributes.NotContentIndexed), $"NotContentIndexed missing: {attributes}");
    }

    // Windows does not let an ordinary open recreate a hidden file, so a copy
    // that carries Hidden has to be able to run over its own earlier result.
    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_Overwriting_TheEarlierCopyOfAHiddenFile_Succeeds(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.txt");
        File.WriteAllText(file.Path, "first");
        File.SetAttributes(file.Path, FileAttributes.Hidden);
        await Copy(kind, file, root, "copy.txt");
        File.SetAttributes(file.Path, FileAttributes.Normal);
        File.WriteAllText(file.Path, "second");
        File.SetAttributes(file.Path, FileAttributes.Hidden);

        var copy = await Copy(kind, file, root, "copy.txt", overwrite: true);

        Assert.Equal("second", File.ReadAllText(copy.Path));
        var attributes = File.GetAttributes(copy.Path);
        Assert.True(attributes.HasFlag(FileAttributes.Hidden), $"Hidden missing: {attributes}");
    }

    // As File.Copy: an ordinary file does not replace a hidden one, and the
    // refused copy leaves the hidden file as it was.
    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_OfAnOrdinaryFile_OverAHiddenOne_IsRefused(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.txt");
        file.SetText("new");
        var hidden = root.CreateFile("hidden.txt");
        hidden.SetText("kept");
        File.SetAttributes(hidden.Path, FileAttributes.Hidden);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => Copy(kind, file, root, "hidden.txt", overwrite: true));

        Assert.Equal("kept", File.ReadAllText(hidden.Path));
        Assert.True(File.GetAttributes(hidden.Path).HasFlag(FileAttributes.Hidden));
    }

    // === Windows alternate data streams ===
    // Zone.Identifier is the stream that marks a file as downloaded from the
    // internet; an application may keep data of its own in others.

    private const string ZoneMark = "[ZoneTransfer]\r\nZoneId=3\r\n";

    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_KeepsTheAlternateDataStreams(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("download.bin");
        var content = new byte[FileEntry.ReadBufferSize + 10];
        file.SetBytes(content);
        var notes = new byte[FileEntry.ReadBufferSize * 2 + 3];
        Array.Fill(notes, (byte)7);
        File.WriteAllText(file.Path + ":Zone.Identifier", ZoneMark);
        File.WriteAllBytes(file.Path + ":notes", notes);
        var progress = new LastReport();

        var copy = await Copy(kind, file, root, "copy.bin", progress: progress);

        Assert.Equal(content.Length, new FileInfo(copy.Path).Length);
        Assert.Equal(ZoneMark, File.ReadAllText(copy.Path + ":Zone.Identifier"));
        Assert.Equal(notes, File.ReadAllBytes(copy.Path + ":notes"));
        // Progress counts the content alone, whatever else travels with it.
        if (kind is CopyKind.SyncWithProgress or CopyKind.AsyncWithProgress)
        {
            Assert.Equal(content.Length, progress.Last.BytesTransferred);
            Assert.Equal(content.Length, progress.Last.TotalBytes);
        }
    }

    [WindowsOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryCopy_KeepsTheAlternateDataStreamsOfItsFiles(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var directory = root.CreateDirectory("source");
        var file = directory.CreateFile("download.txt");
        file.SetText("data");
        File.WriteAllText(file.Path + ":Zone.Identifier", ZoneMark);

        var copy = async
            ? await directory.CopyToAsync(root, "copy")
            : directory.CopyTo(root, "copy");

        var copyPath = Path.Combine(copy.Path, "download.txt");
        Assert.Equal("data", File.ReadAllText(copyPath));
        Assert.Equal(ZoneMark, File.ReadAllText(copyPath + ":Zone.Identifier"));
    }

    // === macOS extended attributes and access control lists ===
    // Extended attributes hold the quarantine mark of a downloaded file, the
    // Finder tags and whatever an application stores beside the content.
    // File.Copy carries them and the ACL; the netstandard2.0 build is checked
    // where File.Copy does the copy.

    private const string TestAttribute = "com.filehub.test";

    [MacOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
#if !FILEHUB_NETSTANDARD
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.AsyncWithProgress)]
#endif
    public async Task Copy_KeepsTheExtendedAttributes(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("download.bin");
        var content = new byte[FileEntry.ReadBufferSize + 10];
        file.SetBytes(content);
        Run("/usr/bin/xattr", "-w", TestAttribute, "kept", file.Path);

        var copy = await Copy(kind, file, root, "copy.bin");

        Assert.Equal(content.Length, new FileInfo(copy.Path).Length);
        Assert.Equal("kept", Run("/usr/bin/xattr", "-p", TestAttribute, copy.Path));
    }

    [MacOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
#if !FILEHUB_NETSTANDARD
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.AsyncWithProgress)]
#endif
    public async Task Copy_KeepsTheAccessControlList(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("shared.txt");
        file.SetText("data");
        Run("/bin/chmod", "+a", "everyone allow read", file.Path);

        var copy = await Copy(kind, file, root, "copy.txt");

        Assert.Equal("data", File.ReadAllText(copy.Path));
        Assert.Contains("everyone allow read", Run("/bin/ls", "-le", copy.Path));
    }

    [MacOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryCopy_KeepsTheExtendedAttributesOfItsFiles(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var directory = root.CreateDirectory("source");
        var file = directory.CreateFile("download.txt");
        file.SetText("data");
        Run("/usr/bin/xattr", "-w", TestAttribute, "kept", file.Path);

        var copy = async
            ? await directory.CopyToAsync(root, "copy")
            : directory.CopyTo(root, "copy");

        var copyPath = Path.Combine(copy.Path, "download.txt");
        Assert.Equal("data", File.ReadAllText(copyPath));
        Assert.Equal("kept", Run("/usr/bin/xattr", "-p", TestAttribute, copyPath));
    }

    // The system's own tools read and write what .NET has no API for.
    private static string Run(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{tool} {string.Join(' ', arguments)}: {error}");
        return output.TrimEnd('\n');
    }

    // A read-only file cannot be deleted on Windows, so the temp directory
    // could not clean up after itself.
    private static void ClearAttributes(TempDirectory temp)
    {
        foreach (var path in Directory.EnumerateFiles(temp.Path, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, FileAttributes.Normal);
    }

    private sealed class IgnoredProgress : IProgress<TransferStatus>
    {
        public void Report(TransferStatus value) { }
    }

    private sealed class LastReport : IProgress<TransferStatus>
    {
        public TransferStatus Last { get; private set; }

        public void Report(TransferStatus value) => Last = value;
    }

    // Report() runs inline on the copy loop, while the destination is still
    // open and only part of the content is in it.
    [UnsupportedOSPlatform("windows")]
    private sealed class ModeCollector : IProgress<TransferStatus>
    {
        private readonly string _destinationPath;

        public ModeCollector(string destinationPath) => _destinationPath = destinationPath;

        public List<UnixFileMode> Modes { get; } = new();

        public void Report(TransferStatus value) => Modes.Add(File.GetUnixFileMode(_destinationPath));
    }
}
