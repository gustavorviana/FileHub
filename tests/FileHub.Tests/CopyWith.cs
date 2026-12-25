using FileHub.Local;

namespace FileHub.Tests;

/// <summary>
/// The four ways a Local copy can run, through the overloads that take
/// options, so a test can ask for a choice of metadata on each of them.
/// </summary>
internal static class CopyWith
{
    public static bool HasProgress(LocalCopyTraitsTests.CopyKind kind)
        => kind == LocalCopyTraitsTests.CopyKind.SyncWithProgress || kind == LocalCopyTraitsTests.CopyKind.AsyncWithProgress;

    public static bool IsAsync(LocalCopyTraitsTests.CopyKind kind)
        => kind == LocalCopyTraitsTests.CopyKind.Async || kind == LocalCopyTraitsTests.CopyKind.AsyncWithProgress;

    public static LocalCopyOptions Options(LocalCopyTraitsTests.CopyKind kind, CopyMetadata? metadata, bool overwrite = false)
        => new() { Metadata = metadata, Overwrite = overwrite, Progress = HasProgress(kind) ? new NoProgress() : null };

    public static async Task<FileEntry> Copy(
        LocalCopyTraitsTests.CopyKind kind, FileEntry file, DirectoryEntry directory, string name,
        CopyMetadata? metadata, bool overwrite = false)
    {
        var options = Options(kind, metadata, overwrite);
        return IsAsync(kind)
            ? await file.CopyToAsync(directory, name, options)
            : file.CopyTo(directory, name, options);
    }

    public static async Task<FileEntry> Move(
        LocalCopyTraitsTests.CopyKind kind, FileEntry file, DirectoryEntry directory, string name,
        CopyMetadata? metadata, bool overwrite = false)
    {
        var options = Options(kind, metadata, overwrite);
        return IsAsync(kind)
            ? await file.MoveToAsync(directory, name, options)
            : file.MoveTo(directory, name, options);
    }
}
