using FileHub.Memory;

namespace FileHub.Tests;

/// <summary>
/// Tests for the behavior defined in the FileSystemEntry base class —
/// name/read-only handling, async defaults, dispose. Exercised through
/// the MemoryFileHub concrete types.
/// </summary>
public class FileSystemEntryTests
{
    private static DirectoryEntry NewRoot() => new MemoryFileHub().Root;

    [Fact]
    public void ValidateName_NullOrEmpty_Throws()
    {
        var root = NewRoot();
        // null -> ArgumentNullException; empty/whitespace -> ArgumentException.
        Assert.Throws<ArgumentNullException>(() => root.CreateFile(null));
        Assert.Throws<ArgumentException>(() => root.CreateFile(""));
        Assert.Throws<ArgumentNullException>(() => root.CreateDirectory(null));
        Assert.Throws<ArgumentException>(() => root.CreateDirectory(""));
    }

    public static IEnumerable<object[]> InvalidNameChars()
    {
        // ValidateName applies FileHub's portable rule set (PathUtil):
        // control characters are rejected on every OS, so a hub that is not
        // bound to a real file system behaves the same on Windows and Linux.
        // OS-specific characters (e.g. Windows <>:"|?*) are a concern of the
        // Local driver only, via PathUtil.ValidateLocalName.
        yield return new object[] { "a\tb.txt" };
        yield return new object[] { "a\nb.txt" };
        yield return new object[] { "a\0b.txt" };
    }

    [Theory]
    [MemberData(nameof(InvalidNameChars))]
    public void ValidateName_InvalidCharacters_Throws(string name)
    {
        var root = NewRoot();
        Assert.Throws<ArgumentException>(() => root.CreateFile(name));
    }

    [Fact]
    public void ValidateName_OsSpecificCharacters_AcceptedInMemory()
    {
        // Deterministic across OSes: names that only Windows forbids on disk
        // are legal in the memory driver.
        var root = NewRoot();
        var file = root.CreateFile("a<b>.txt");
        Assert.True(file.Exists());
    }

    [Theory]
    [InlineData("a/b.txt")]
    [InlineData("a\\b.txt")]
    public void CreateFile_NestedPath_CreatesIntermediateDirectories(string name)
    {
        var root = NewRoot();
        var file = root.CreateFile(name);
        Assert.Equal("b.txt", file.Name);
    }

    [Fact]
    public void IsReadOnly_DefaultsToFalse()
    {
        var root = NewRoot();
        Assert.False(root.IsReadOnly);
        var file = root.CreateFile("a.txt");
        Assert.False(file.IsReadOnly);
    }

    [Fact]
    public async Task ExistsAsync_DelegatesToSync()
    {
        var root = NewRoot();
        var file = root.CreateFile("a.txt");

        Assert.True(await file.ExistsAsync());
        file.Delete();
        Assert.False(await file.ExistsAsync());
    }

    [Fact]
    public async Task ExistsAsync_Canceled_Throws()
    {
        var file = NewRoot().CreateFile("a.txt");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => file.ExistsAsync(cts.Token));
    }

#if !FILEHUB_NETSTANDARD
    // Not honored by the netstandard2.0 build: StreamReader.ReadToEndAsync
    // takes no token there, so a cancel is only seen before the read starts.
    [Fact]
    public async Task ReadAllTextAsync_CanceledMidRead_Throws()
    {
        // The token reaches ReadToEndAsync, so a cancel stops a long read
        // between buffer refills instead of only being checked up front.
        using var cts = new CancellationTokenSource();
        var file = new StreamOnlyFile(() => new CancelOnFirstReadStream(new byte[64 * 1024], cts));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => file.ReadAllTextAsync(cts.Token));
    }
#endif

    private sealed class CancelOnFirstReadStream : MemoryStream
    {
        private readonly CancellationTokenSource _cts;

        public CancelOnFirstReadStream(byte[] data, CancellationTokenSource cts) : base(data) => _cts = cts;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = base.ReadAsync(buffer, cancellationToken);
            _cts.Cancel();
            return read;
        }
    }

    private sealed class StreamOnlyFile : FileEntry
    {
        private readonly Func<Stream> _open;

        public StreamOnlyFile(Func<Stream> open) : base("fake.txt") => _open = open;

        public override string Path => Name;
        public override long Length => 0;
        public override DirectoryEntry Parent => null!;
        public override DateTime CreationTimeUtc => default;
        public override DateTime LastWriteTimeUtc => default;
        public override bool Exists() => true;
        public override Stream GetReadStream() => _open();
        public override Stream GetWriteStream(FileWriteOptions? options = null) => throw new NotSupportedException();
        public override void Delete() => throw new NotSupportedException();
        public override FileEntry Rename(string newName) => throw new NotSupportedException();
        public override FileEntry MoveTo(DirectoryEntry directory, string name, IProgress<TransferStatus>? progress = null, bool overwrite = false)
            => throw new NotSupportedException();
    }

    [Fact]
    public void Dispose_MarksEntryDisposed()
    {
        var root = NewRoot();
        var file = root.CreateFile("a.txt");

        file.Dispose();

        // Exists check on memory file returns false after dispose
        Assert.False(file.Exists());
    }

    [Fact]
    public void Name_UpdatedAfterRename()
    {
        var file = NewRoot().CreateFile("a.txt");
        file.Rename("b.txt");
        Assert.Equal("b.txt", file.Name);
    }
}
