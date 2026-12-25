using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
#if NET8_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif

namespace FileHub
{
    public static class FileHubExtensions
    {
        public static FileEntry AsReadOnly(this FileEntry file)
        {
            if (file.IsReadOnly) return file;
            return new ReadOnlyFileWrapper(file);
        }

        public static DirectoryEntry AsReadOnly(this DirectoryEntry directory)
        {
            if (directory.IsReadOnly) return directory;
            return new ReadOnlyDirectoryWrapper(directory);
        }
    }

    internal class ReadOnlyFileWrapper : FileEntry
    {
        private readonly FileEntry _inner;
        private DirectoryEntry _parentWrapped;

        public override string Path => _inner.Path;
        public override DirectoryEntry Parent =>
            _parentWrapped ??= _inner.Parent != null ? new ReadOnlyDirectoryWrapper(_inner.Parent) : null;
        public override long Length => _inner.Length;
        public override DateTime CreationTimeUtc => _inner.CreationTimeUtc;
        public override DateTime LastWriteTimeUtc => _inner.LastWriteTimeUtc;

        internal ReadOnlyFileWrapper(FileEntry inner) : base(inner.Name)
        {
            _inner = inner;
            IsReadOnly = true;
        }

        public override bool Exists() => _inner.Exists();
        public override Stream GetReadStream() => _inner.GetReadStream();

        // Forward the read-side async members so the driver's own async
        // implementation runs instead of the base sync-wrapping defaults
        // (which would open the stream inline on the caller's thread).
        public override Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
            => _inner.ExistsAsync(cancellationToken);
        public override Task<Stream> GetReadStreamAsync(CancellationToken cancellationToken = default)
            => _inner.GetReadStreamAsync(cancellationToken);

        public override Stream GetWriteStream(FileWriteOptions options = null) { ThrowIfReadOnly(); return null; }
        public override void Delete() => ThrowIfReadOnly();
        public override FileEntry Rename(string newName) { ThrowIfReadOnly(); return null; }
        public override FileEntry MoveTo(DirectoryEntry directory, string name, IProgress<TransferStatus> progress = null, bool overwrite = false) { ThrowIfReadOnly(); return null; }
        public override FileEntry MoveTo(DirectoryEntry directory, string name, FileCopyOptions options) { ThrowIfReadOnly(); return null; }

        // Copying only reads this file. With options the copy goes to the
        // wrapped file, so the options its driver defines are honored and not
        // silently dropped by the generic stream copy.
        public override FileEntry CopyTo(DirectoryEntry directory, string name, FileCopyOptions options)
            => _inner.CopyTo(directory, name, options);
        public override Task<FileEntry> CopyToAsync(DirectoryEntry directory, string name, FileCopyOptions options, CancellationToken cancellationToken = default)
            => _inner.CopyToAsync(directory, name, options, cancellationToken);
    }

    internal class ReadOnlyDirectoryWrapper : DirectoryEntry
    {
        private readonly DirectoryEntry _inner;
        private DirectoryEntry _parentWrapped;

        public override string Path => _inner.Path;
        public override DirectoryEntry Parent =>
            _parentWrapped ??= _inner.Parent != null ? new ReadOnlyDirectoryWrapper(_inner.Parent) : null;
        public override DateTime CreationTimeUtc => _inner.CreationTimeUtc;
        public override DateTime LastWriteTimeUtc => _inner.LastWriteTimeUtc;

        internal ReadOnlyDirectoryWrapper(DirectoryEntry inner) : base(inner.Name, rootPath: null)
        {
            _inner = inner;
            IsReadOnly = true;
        }

        public override bool Exists() => _inner.Exists();
        public override bool FileExists(string name) => _inner.FileExists(name);
        public override bool DirectoryExists(string name) => _inner.DirectoryExists(name);
        // Forward to inner so the driver's single-request Exists is preserved
        // instead of the base two-probe fallback.
        public override bool Exists(string name) => _inner.Exists(name);
        public override Task<bool> ExistsAsync(string name, CancellationToken cancellationToken = default)
            => _inner.ExistsAsync(name, cancellationToken);

        public override Task<bool> FileExistsAsync(string name, CancellationToken cancellationToken = default)
            => _inner.FileExistsAsync(name, cancellationToken);
        public override Task<bool> DirectoryExistsAsync(string name, CancellationToken cancellationToken = default)
            => _inner.DirectoryExistsAsync(name, cancellationToken);

        public override bool TryOpenFile(string name, out FileEntry file)
        {
            if (_inner.TryOpenFile(name, out var f))
            {
                file = f.AsReadOnly();
                return true;
            }
            file = null;
            return false;
        }

        public override async Task<(FileEntry File, bool Exists)> TryOpenFileAsync(string name, CancellationToken cancellationToken = default)
        {
            var (f, exists) = await _inner.TryOpenFileAsync(name, cancellationToken).ConfigureAwait(false);
            return (exists ? f.AsReadOnly() : null, exists);
        }

        public override IEnumerable<FileEntry> GetFiles(string searchPattern = "*", FileListOffset offset = default, int? limit = null)
        {
            return _inner.GetFiles(searchPattern, offset, limit).Select(f => f.AsReadOnly());
        }

        public override bool TryOpenDirectory(string name, out DirectoryEntry directory)
        {
            if (_inner.TryOpenDirectory(name, out var d))
            {
                directory = d.AsReadOnly();
                return true;
            }
            directory = null;
            return false;
        }

        public override async Task<(DirectoryEntry Directory, bool Exists)> TryOpenDirectoryAsync(string name, CancellationToken cancellationToken = default)
        {
            var (d, exists) = await _inner.TryOpenDirectoryAsync(name, cancellationToken).ConfigureAwait(false);
            return (exists ? d.AsReadOnly() : null, exists);
        }

        public override IEnumerable<DirectoryEntry> GetDirectories(string searchPattern = "*")
        {
            return _inner.GetDirectories(searchPattern).Select(d => d.AsReadOnly());
        }

        // Forward the read-side async members so the driver's own async
        // implementation runs instead of the base defaults, which wrap the
        // sync members and would do the I/O on the caller's thread.
        public override Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
            => _inner.ExistsAsync(cancellationToken);

#if NET8_0_OR_GREATER
        public override async IAsyncEnumerable<FileEntry> GetFilesAsync(
            string searchPattern = "*",
            FileListOffset offset = default,
            int? limit = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var file in _inner.GetFilesAsync(searchPattern, offset, limit, cancellationToken).ConfigureAwait(false))
                yield return file.AsReadOnly();
        }

        public override async IAsyncEnumerable<DirectoryEntry> GetDirectoriesAsync(
            string searchPattern = "*",
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var directory in _inner.GetDirectoriesAsync(searchPattern, cancellationToken).ConfigureAwait(false))
                yield return directory.AsReadOnly();
        }

        public override async IAsyncEnumerable<DirectoryEntry> GetDirectoriesAsync(
            string searchPattern,
            FileListOffset offset,
            int? limit = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var directory in _inner.GetDirectoriesAsync(searchPattern, offset, limit, cancellationToken).ConfigureAwait(false))
                yield return directory.AsReadOnly();
        }
#else
        public override async Task<IEnumerable<FileEntry>> GetFilesAsync(string searchPattern = "*", FileListOffset offset = default, int? limit = null, CancellationToken cancellationToken = default)
            => (await _inner.GetFilesAsync(searchPattern, offset, limit, cancellationToken).ConfigureAwait(false))
                .Select(f => f.AsReadOnly());

        public override async Task<IEnumerable<DirectoryEntry>> GetDirectoriesAsync(string searchPattern = "*", CancellationToken cancellationToken = default)
            => (await _inner.GetDirectoriesAsync(searchPattern, cancellationToken).ConfigureAwait(false))
                .Select(d => d.AsReadOnly());

        public override async Task<IEnumerable<DirectoryEntry>> GetDirectoriesAsync(string searchPattern, FileListOffset offset, int? limit = null, CancellationToken cancellationToken = default)
            => (await _inner.GetDirectoriesAsync(searchPattern, offset, limit, cancellationToken).ConfigureAwait(false))
                .Select(d => d.AsReadOnly());
#endif

        // Write operations - all throw
        public override FileEntry CreateFile(string name) { ThrowIfReadOnly(); return null; }
        public override Task<FileEntry> CreateFileAsync(string name, CancellationToken cancellationToken = default) { ThrowIfReadOnly(); return Task.FromResult<FileEntry>(null); }
        public override DirectoryEntry CreateDirectory(string name) { ThrowIfReadOnly(); return null; }
        public override Task<DirectoryEntry> CreateDirectoryAsync(string name, CancellationToken cancellationToken = default) { ThrowIfReadOnly(); return Task.FromResult<DirectoryEntry>(null); }
        public override void Delete(bool recursive = false) => ThrowIfReadOnly();
        public override void Delete(string name, bool recursive = false) => ThrowIfReadOnly();
        public override Task DeleteAsync(bool recursive = false, CancellationToken cancellationToken = default) { ThrowIfReadOnly(); return Task.CompletedTask; }
        public override Task DeleteAsync(string name, bool recursive = false, CancellationToken cancellationToken = default) { ThrowIfReadOnly(); return Task.CompletedTask; }
        public override DirectoryEntry Rename(string newName) { ThrowIfReadOnly(); return null; }
        public override DirectoryEntry MoveTo(DirectoryEntry directory, string name, bool overwrite = false) { ThrowIfReadOnly(); return null; }
        public override DirectoryEntry CopyTo(DirectoryEntry directory, string name, bool overwrite = false) { ThrowIfReadOnly(); return null; }
        // Refused before the tree is measured for the progress total.
        public override DirectoryEntry CopyTo(DirectoryEntry directory, string name, DirectoryCopyOptions options) { ThrowIfReadOnly(); return null; }
        public override Task<DirectoryEntry> CopyToAsync(DirectoryEntry directory, string name, DirectoryCopyOptions options, CancellationToken cancellationToken = default) { ThrowIfReadOnly(); return Task.FromResult<DirectoryEntry>(null); }
    }
}
