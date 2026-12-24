namespace FileHub.NetStandard.Tests;

/// <summary>
/// Empty destination directory that creates <see cref="RecordingFile"/>
/// entries — the target of a base-class <c>FileEntry.CopyToAsync</c>.
/// </summary>
internal sealed class RecordingDirectory : DirectoryEntry
{
    public RecordingDirectory() : base("recording", rootPath: null) { }

    /// <summary>The file created by the last <c>CreateFileAsync</c> call.</summary>
    public RecordingFile? Created { get; private set; }

    public override string Path => "/recording";
    public override DirectoryEntry Parent => null!;
    public override DateTime CreationTimeUtc => default;
    public override DateTime LastWriteTimeUtc => default;

    public override bool Exists() => true;

    public override Task<FileEntry> CreateFileAsync(string name, CancellationToken cancellationToken = default)
    {
        Created = new RecordingFile(name);
        return Task.FromResult<FileEntry>(Created);
    }

    public override Task<(FileEntry File, bool Exists)> TryOpenFileAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult<(FileEntry File, bool Exists)>((null!, false));

    public override Task<DirectoryEntry> CreateDirectoryAsync(string name, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public override Task<(DirectoryEntry Directory, bool Exists)> TryOpenDirectoryAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult<(DirectoryEntry Directory, bool Exists)>((null!, false));

    public override Task<bool> FileExistsAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    public override Task<bool> DirectoryExistsAsync(string name, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    public override Task DeleteAsync(bool recursive = false, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public override Task DeleteAsync(string name, bool recursive = false, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public override IEnumerable<FileEntry> GetFiles(string searchPattern = "*", FileListOffset offset = default, int? limit = null)
        => Array.Empty<FileEntry>();

    public override IEnumerable<DirectoryEntry> GetDirectories(string searchPattern = "*")
        => Array.Empty<DirectoryEntry>();
}
