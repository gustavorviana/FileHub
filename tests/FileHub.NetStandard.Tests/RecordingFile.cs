namespace FileHub.NetStandard.Tests;

/// <summary>
/// <see cref="FileEntry"/> whose write stream is a <see cref="RecordingStream"/>,
/// so the base class's stream handling can be observed without a driver.
/// </summary>
internal sealed class RecordingFile : FileEntry
{
    private readonly byte[] _content;

    public RecordingFile(string name, byte[]? content = null) : base(name)
        => _content = content ?? Array.Empty<byte>();

    /// <summary>The stream handed out by the last <see cref="GetWriteStream"/> call.</summary>
    public RecordingStream WriteStream { get; private set; } = new();

    /// <summary>Applied to every write stream this file opens.</summary>
    public Exception? FlushAsyncFailure { get; set; }

    public override string Path => Name;
    public override long Length => _content.Length;
    public override DirectoryEntry Parent => null!;
    public override DateTime CreationTimeUtc => default;
    public override DateTime LastWriteTimeUtc => default;

    public override bool Exists() => true;

    public override Stream GetReadStream() => new MemoryStream(_content, writable: false);

    public override Stream GetWriteStream(FileWriteOptions? options = null)
        => WriteStream = new RecordingStream { FlushAsyncFailure = FlushAsyncFailure };

    public override void Delete() => throw new NotSupportedException();
    public override FileEntry Rename(string newName) => throw new NotSupportedException();
    public override FileEntry MoveTo(DirectoryEntry directory, string name, IProgress<TransferStatus>? progress = null, bool overwrite = false)
        => throw new NotSupportedException();
}
