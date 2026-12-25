namespace FileHub.Tests;

/// <summary>
/// A directory of a driver that knows nothing about
/// <see cref="DirectoryCopyOptions"/>: it implements what
/// <see cref="DirectoryEntry"/> requires over another directory, and has its
/// own check in the copy that takes <c>overwrite</c>. Shows what the base
/// class does with the options on its own.
/// </summary>
internal sealed class PlainDirectory : DirectoryEntry
{
    private readonly DirectoryEntry _inner;

    public PlainDirectory(DirectoryEntry inner) : base(inner.Name, rootPath: null)
    {
        _inner = inner;
    }

    /// <summary>How many times this driver's own copy ran.</summary>
    public int OwnCopies { get; private set; }

    /// <summary>Makes this driver's own copy refuse, as a check of its own would.</summary>
    public bool RefusesCopies { get; set; }

    public override string Path => _inner.Path;
    public override DirectoryEntry Parent => _inner.Parent;
    public override DateTime CreationTimeUtc => _inner.CreationTimeUtc;
    public override DateTime LastWriteTimeUtc => _inner.LastWriteTimeUtc;

    public override bool Exists() => _inner.Exists();

    public override Task<DirectoryEntry> CopyToAsync(DirectoryEntry directory, string name, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        OwnCopies++;
        if (RefusesCopies)
            throw new FileHubException("This driver refuses the copy.");
        return base.CopyToAsync(directory, name, overwrite, cancellationToken);
    }

    public override Task<FileEntry> CreateFileAsync(string name, CancellationToken cancellationToken = default)
        => _inner.CreateFileAsync(name, cancellationToken);

    public override Task<(FileEntry File, bool Exists)> TryOpenFileAsync(string name, CancellationToken cancellationToken = default)
        => _inner.TryOpenFileAsync(name, cancellationToken);

    public override Task<DirectoryEntry> CreateDirectoryAsync(string name, CancellationToken cancellationToken = default)
        => _inner.CreateDirectoryAsync(name, cancellationToken);

    public override Task<(DirectoryEntry Directory, bool Exists)> TryOpenDirectoryAsync(string name, CancellationToken cancellationToken = default)
        => _inner.TryOpenDirectoryAsync(name, cancellationToken);

    public override Task<bool> FileExistsAsync(string name, CancellationToken cancellationToken = default)
        => _inner.FileExistsAsync(name, cancellationToken);

    public override Task<bool> DirectoryExistsAsync(string name, CancellationToken cancellationToken = default)
        => _inner.DirectoryExistsAsync(name, cancellationToken);

    public override Task DeleteAsync(bool recursive = false, CancellationToken cancellationToken = default)
        => _inner.DeleteAsync(recursive, cancellationToken);

    public override Task DeleteAsync(string name, bool recursive = false, CancellationToken cancellationToken = default)
        => _inner.DeleteAsync(name, recursive, cancellationToken);

    public override IEnumerable<FileEntry> GetFiles(string searchPattern = "*", FileListOffset offset = default, int? limit = null)
        => _inner.GetFiles(searchPattern, offset, limit);

    public override IEnumerable<DirectoryEntry> GetDirectories(string searchPattern = "*")
        => _inner.GetDirectories(searchPattern);
}
