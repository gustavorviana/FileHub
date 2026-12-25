using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
#if NET8_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif

namespace FileHub.Local
{
    public class LocalDirectory : DirectoryEntry
    {
        public override string Path { get; }
        public override DirectoryEntry Parent { get; }

        public override DateTime CreationTimeUtc => new DirectoryInfo(Path).CreationTimeUtc;
        public override DateTime LastWriteTimeUtc => new DirectoryInfo(Path).LastWriteTimeUtc;

        /// <summary>
        /// What copies of this hub's files carry when the call does not say
        /// (<see cref="LocalHubOptions.CopyMetadata"/>). Handed down from the
        /// hub's root to every directory opened through it.
        /// </summary>
        internal CopyMetadata? DefaultCopyMetadata { get; }

        internal LocalDirectory(string path, string rootPath, DirectoryEntry parent, CopyMetadata? copyMetadata = null)
            : base(GetDirectoryName(path), rootPath)
        {
            Path = path;
            Parent = parent;
            DefaultCopyMetadata = copyMetadata ?? (parent as LocalDirectory)?.DefaultCopyMetadata;

            if (!Directory.Exists(Path))
                Directory.CreateDirectory(Path);
        }

        // === File operations ===

        public override FileEntry CreateFile(string name)
        {
            ThrowIfReadOnly();
            var (head, rest) = SplitPath(name);
            if (rest != null)
            {
                var dir = OpenOrCreateChildDirectory(head, createIfNotExists: true);
                return dir.CreateFile(rest);
            }
            PathUtil.ValidateLocalName(head);
            var filePath = ResolveSafePath(head);
            if (Directory.Exists(filePath) || File.Exists(filePath))
                throw new FileAlreadyExistsException(filePath);

            try
            {
                File.Create(filePath).Dispose();
            }
            catch (IOException ex)
            {
                // Never leak raw System.IO exceptions to callers.
                if (Directory.Exists(filePath))
                    throw new FileAlreadyExistsException(filePath);

                throw new FileHubException($"Failed to create file \"{filePath}\".", ex);
            }
            return new LocalFile(this, head);
        }

        public override FileEntry CreateFile(string name, bool overwrite)
        {
            ThrowIfReadOnly();
            if (overwrite)
                DeleteIfExists(name);
            return CreateFile(name);
        }

        public override FileEntry CreateFile(string name, byte[] bytes, FileWriteOptions options = null)
        {
            ThrowIfReadOnly();
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            var file = CreateFile(name);
            file.SetBytes(bytes, options);
            return file;
        }

        public override bool TryOpenFile(string name, out FileEntry file)
        {
            var (head, rest) = SplitPath(name);
            if (rest != null)
            {
                if (!TryOpenDirectory(head, out var dir))
                {
                    file = null;
                    return false;
                }
                return dir.TryOpenFile(rest, out file);
            }
            PathUtil.ValidateLocalName(head);
            file = null;

            var filePath = ResolveSafePath(head);
            if (!File.Exists(filePath))
                return false;

            file = new LocalFile(this, head);
            return true;
        }

        public override FileEntry OpenFile(string name, bool createIfNotExists)
        {
            var (head, rest) = SplitPath(name);
            if (rest != null)
                return OpenOrCreateChildDirectory(head, createIfNotExists).OpenFile(rest, createIfNotExists);

            if (TryOpenFile(head, out var file))
                return file;
            if (createIfNotExists)
                return CreateFile(head);

            throw new FileNotFoundException($"The file \"{CombineChildPath(name)}\" was not found.");
        }

        public override IEnumerable<FileEntry> GetFiles(string searchPattern = "*", FileListOffset offset = default, int? limit = null)
        {
            ValidatePaging(limit);
            return GetFilesIterator(searchPattern, offset, limit);
        }

        private IEnumerable<FileEntry> GetFilesIterator(string searchPattern, FileListOffset offset, int? limit)
        {
            foreach (var name in ListFileNames(searchPattern, offset, limit, CancellationToken.None))
                yield return new LocalFile(this, name);
        }

        // One pass over the OS listing, shared by the sync and async
        // enumerations: reparse points dropped, ordinal name order, then the
        // offset/limit slice. The token is checked per OS entry so a cancel
        // stops a long listing on a slow volume instead of waiting for the
        // whole directory.
        private List<string> ListFileNames(string searchPattern, FileListOffset offset, int? limit, CancellationToken cancellationToken)
        {
            var names = new List<string>();
            foreach (var file in new DirectoryInfo(Path).EnumerateFiles(searchPattern, SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ShouldSkipLink(file)) continue;
                if (offset.IsNamed && string.CompareOrdinal(file.Name, offset.Name) < 0) continue;
                names.Add(file.Name);
            }

            names.Sort(StringComparer.Ordinal);
            var start = offset.IsNamed ? 0 : Math.Min(offset.Index, names.Count);
            var count = Math.Min(limit ?? int.MaxValue, names.Count - start);
            return names.GetRange(start, count);
        }

        // === Directory operations ===

        public override DirectoryEntry CreateDirectory(string name)
        {
            ThrowIfReadOnly();
            var segments = PathUtil.SplitAndValidateSegments(name, PathUtil.ValidateLocalName);
            var dirPath = ResolveSafePath(string.Join("/", segments));
            try
            {
                Directory.CreateDirectory(dirPath);
            }
            catch (IOException ex)
            {
                // Never leak raw System.IO exceptions to callers.
                if (File.Exists(dirPath))
                    throw new FileAlreadyExistsException(dirPath);
                throw new FileHubException($"Failed to create directory \"{dirPath}\".", ex);
            }
            return BuildDirectoryChain(segments);
        }

        public override bool TryOpenDirectory(string name, out DirectoryEntry directory)
        {
            string[] segments;
            try
            {
                segments = PathUtil.SplitAndValidateSegments(name, PathUtil.ValidateLocalName);
            }
            catch (ArgumentException)
            {
                directory = null;
                return false;
            }
            var dirPath = ResolveSafePath(string.Join("/", segments));
            if (!Directory.Exists(dirPath))
            {
                directory = null;
                return false;
            }
            directory = BuildDirectoryChain(segments);
            return true;
        }

        public override DirectoryEntry OpenDirectory(string name, bool createIfNotExists)
        {
            var (head, rest) = SplitPath(name);
            var directory = OpenOrCreateChildDirectory(head, createIfNotExists);
            return rest == null ? directory : directory.OpenDirectory(rest, createIfNotExists);
        }

        protected override DirectoryEntry OpenOrCreateChildDirectory(string segment, bool createIfNotExists)
        {
            if (TryOpenDirectory(segment, out var directory))
                return directory;
            if (createIfNotExists)
                return CreateDirectory(segment);

            throw new DirectoryNotFoundException($"The directory \"{CombineChildPath(segment)}\" was not found.");
        }

        public override IEnumerable<DirectoryEntry> GetDirectories(string searchPattern = "*")
            => GetDirectoriesIterator(searchPattern, default, null);

        public override IEnumerable<DirectoryEntry> GetDirectories(string searchPattern, FileListOffset offset, int? limit = null)
        {
            ValidatePaging(limit);
            return GetDirectoriesIterator(searchPattern, offset, limit);
        }

        private IEnumerable<DirectoryEntry> GetDirectoriesIterator(string searchPattern, FileListOffset offset, int? limit)
        {
            foreach (var path in ListDirectoryPaths(searchPattern, offset, limit, CancellationToken.None))
                yield return new LocalDirectory(path, RootPath, this);
        }

        // OS order (no sort), with the base paging rules applied to the names
        // so skipped entries never pay the LocalDirectory constructor's stat.
        // The token is checked per OS entry, as in ListFileNames.
        private List<string> ListDirectoryPaths(string searchPattern, FileListOffset offset, int? limit, CancellationToken cancellationToken)
        {
            var paths = new List<string>();
            var skipped = 0;
            foreach (var dir in new DirectoryInfo(Path).EnumerateDirectories(searchPattern, SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ShouldSkipLink(dir)) continue;
                if (offset.IsNamed)
                {
                    if (string.CompareOrdinal(dir.Name, offset.Name) < 0) continue;
                }
                else if (skipped < offset.Index)
                {
                    skipped++;
                    continue;
                }
                if (limit.HasValue && paths.Count >= limit.Value) break;
                paths.Add(dir.FullName);
            }
            return paths;
        }

        private LocalDirectory BuildDirectoryChain(string[] segments)
        {
            LocalDirectory current = this;
            foreach (var seg in segments)
            {
                var childPath = System.IO.Path.Combine(current.Path, seg);
                current = new LocalDirectory(childPath, RootPath, current);
            }
            return current;
        }

        // === Common operations ===

        public override bool FileExists(string name)
        {
            var (head, rest) = SplitPath(name);
            if (rest != null)
            {
                if (!TryOpenDirectory(head, out var dir)) return false;
                return dir.FileExists(rest);
            }
            PathUtil.ValidateLocalName(head);
            return File.Exists(ResolveSafePath(head));
        }

        public override bool DirectoryExists(string name)
        {
            var (head, rest) = SplitPath(name);
            if (rest != null)
            {
                if (!TryOpenDirectory(head, out var dir)) return false;
                return dir.DirectoryExists(rest);
            }
            PathUtil.ValidateLocalName(head);
            return Directory.Exists(ResolveSafePath(head));
        }

        public override bool Exists() => Directory.Exists(Path);

        public override bool Exists(string name) => FileExists(name) || DirectoryExists(name);

        public override void Delete(bool recursive = false)
        {
            ThrowIfReadOnly();
            // Surface the non-empty case as the library's own type instead of a
            // raw System.IO.IOException wrapped into a generic FileHubException.
            if (!recursive && Directory.Exists(Path) && Directory.EnumerateFileSystemEntries(Path).Any())
                throw new DirectoryNotEmptyException(Path);
            try
            {
                Directory.Delete(Path, recursive);
            }
            catch (DirectoryNotFoundException)
            {
                // Already gone — deletion is idempotent.
            }
            catch (IOException ex)
            {
                // Never leak raw System.IO exceptions to callers.
                throw new FileHubException($"Failed to delete directory \"{Path}\".", ex);
            }
        }

        public override void Delete(string name, bool recursive = false)
        {
            ThrowIfReadOnly();
            var (head, rest) = SplitPath(name);
            if (rest != null)
            {
                if (TryOpenDirectory(head, out var dir))
                    dir.Delete(rest, recursive);
                return;
            }
            PathUtil.ValidateLocalName(head);
            var fullPath = ResolveSafePath(head);

            var isDir = Directory.Exists(fullPath);
            var isFile = !isDir && File.Exists(fullPath);
            if (!isDir && !isFile)
                return;

            if (isDir && !recursive && Directory.EnumerateFileSystemEntries(fullPath).Any())
                throw new DirectoryNotEmptyException(fullPath);

            try
            {
                if (isDir)
                    Directory.Delete(fullPath, recursive);
                else
                    File.Delete(fullPath);
            }
            catch (IOException ex)
            {
                // Never leak raw System.IO exceptions to callers.
                throw new FileHubException($"Failed to delete \"{fullPath}\".", ex);
            }
        }

        public override void DeleteIfExists(string name)
        {
            ThrowIfReadOnly();
            if (Exists(name))
                Delete(name, recursive: false);
        }

        public override DirectoryEntry Rename(string newName)
        {
            ThrowIfReadOnly();
            NestedPath.EnsureLeaf(newName);

            PathUtil.ValidateLocalName(newName);

            var parentPath = System.IO.Path.GetDirectoryName(Path);
            var newPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(parentPath, newName));

            EnsureWithinRoot(newPath);
#if NET8_0_OR_GREATER
            EnsureNoSymlinkEscape(newPath);
#endif

            // Rename never overwrites — a name already taken is an error.
            if (Directory.Exists(newPath) || File.Exists(newPath))
                throw new FileAlreadyExistsException(newPath);

            try
            {
                Directory.Move(Path, newPath);
            }
            catch (IOException ex)
            {
                // Never leak raw System.IO exceptions to callers.
                if (Directory.Exists(newPath) || File.Exists(newPath))
                    throw new FileAlreadyExistsException(newPath);
                throw new FileHubException($"Failed to rename \"{Path}\" to \"{newName}\".", ex);
            }

            return new LocalDirectory(newPath, RootPath, Parent, DefaultCopyMetadata);
        }

        public override DirectoryEntry MoveTo(DirectoryEntry directory, string name, bool overwrite = false)
        {
            ThrowIfReadOnly();
            var (moved, parent, leaf) = TryMoveInPlace(directory, name);
            if (moved != null)
                return moved;

            var copied = CopyTo(parent, leaf, overwrite);
            DeleteSourceAfterCopy(copied);
            return copied;
        }

        private (DirectoryEntry Moved, DirectoryEntry Parent, string Name) TryMoveInPlace(DirectoryEntry directory, string name)
        {
            if (!(directory is LocalDirectory localDir))
                return (null, directory, name);

            if (NestedPath.HasSeparator(name))
            {
                if (NestedPath.TrySplitLeaf(name, out var subPath, out var leaf))
                    return TryMoveInPlace(localDir.CreateDirectory(subPath), leaf);
                name = leaf;
            }

            PathUtil.ValidateLocalName(name);
            var destPath = localDir.ResolveSafeChildPath(name);

            // Moving onto the same physical path is a caller error — refuse it
            // explicitly. Otherwise the copy+delete fallback would copy the
            // directory onto itself and then delete the source (losing it, and
            // an empty source outright). Mirrors File.Move's self-move refusal.
            if (string.Equals(System.IO.Path.GetFullPath(Path), destPath, StringComparison.OrdinalIgnoreCase))
                throw new FileAlreadyExistsException($"Cannot move directory \"{Path}\" onto itself.", Path);

            // Moving a directory into one of its own descendants would make
            // the copy+delete fallback recurse into the tree it is growing.
            if (IsDescendantPath(destPath))
                throw new FileHubException($"Cannot move directory \"{Path}\" into one of its descendants.");

            if (!Directory.Exists(destPath) && !File.Exists(destPath))
            {
                try
                {
                    Directory.Move(Path, destPath);
                    return (new LocalDirectory(destPath, localDir.RootPath, localDir), null, null);
                }
                catch (IOException)
                {
                    // Cross-volume move is unsupported by Directory.Move —
                    // fall through to copy + delete.
                }
            }

            return (null, localDir, name);
        }

        private void DeleteSourceAfterCopy(DirectoryEntry copied)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
                // Source already gone — move is effectively complete.
            }
            catch (Exception ex)
            {
                throw new PartialMoveException(
                    $"Directory was copied to \"{copied.Path}\" but the original at \"{Path}\" could not be fully deleted. " +
                    "The move is partial — remove the source manually.",
                    sourcePath: Path,
                    destinationPath: copied.Path,
                    innerException: ex);
            }
        }

        public override DirectoryEntry CopyTo(DirectoryEntry directory, string name, bool overwrite = false)
            => CopyTree(directory, name, options: null, overwrite, progress: null);

        public override DirectoryEntry CopyTo(DirectoryEntry directory, string name, DirectoryCopyOptions options)
            => CopyTree(directory, name, options, options?.Overwrite ?? false, options?.Progress);

        // Sync twin of CopyTreeAsync — keep the two in step.
        private DirectoryEntry CopyTree(DirectoryEntry directory, string name, DirectoryCopyOptions options, bool overwrite, IProgress<TransferStatus> progress)
        {
            if (directory == null) throw new ArgumentNullException(nameof(directory));
            var metadata = MetadataFor(directory, options);
            if (directory is LocalDirectory localDir)
                ThrowIfCopyIntoSelf(localDir, name);

            // overwrite: false must not clobber an existing destination — throw
            // before anything is copied. overwrite: true merges, replacing
            // colliding leaves.
            if (!overwrite && directory.Exists(name))
                throw new FileAlreadyExistsException(directory.CombineChildPath(name));

            // Measured before the destination exists, so a copy into a folder
            // that sits beside the files never counts itself.
            var tree = progress == null ? null : new DirectoryCopyProgress(progress, MeasureTree(Path, CancellationToken.None));
            var newDir = directory.CreateDirectory(name);
            DirectoryTreeCopy.CopyContents(this, newDir, FileOptionsFor(overwrite, tree, metadata), tree);
            tree?.Complete();
            return newDir;
        }

        // What the files of a copy into this directory carry: the call's own
        // choice first, then the choice of the hub this directory belongs to,
        // then none (null: what the system's own copy carries). Only a Local
        // destination can hold any of it. A choice this system cannot honor
        // is refused here, before anything is created.
        private CopyMetadata? MetadataFor(DirectoryEntry directory, DirectoryCopyOptions options)
        {
            if (!(directory is LocalDirectory))
                return null;

            var requested = (options as LocalDirectoryCopyOptions)?.Metadata ?? DefaultCopyMetadata;
            if (requested.HasValue)
                CopyPlan.EnsureSupported(requested.Value, nameof(options));
            return requested;
        }

        // One options object for every file of the copy: the progress sink is
        // the directory's, which tells the files apart itself.
        private static FileCopyOptions FileOptionsFor(bool overwrite, DirectoryCopyProgress tree, CopyMetadata? metadata)
            => new LocalCopyOptions { Overwrite = overwrite, Progress = tree, Metadata = metadata };

        // Bytes of every file under the path, for the progress total. Reads
        // the listings only, and leaves the links out as the copy does.
        private static long MeasureTree(string path, CancellationToken cancellationToken)
        {
            long total = 0;
            var directory = new DirectoryInfo(path);
            foreach (var file in directory.EnumerateFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ShouldSkipLink(file)) continue;
                try
                {
                    total += file.Length;
                }
                catch (FileNotFoundException)
                {
                    // Gone since it was listed: nothing of it will be copied.
                }
            }

            foreach (var subDir in directory.EnumerateDirectories())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ShouldSkipLink(subDir))
                    total += MeasureTree(subDir.FullName, cancellationToken);
            }

            return total;
        }

        private void ThrowIfCopyIntoSelf(LocalDirectory destination, string name)
        {
            var destPath = destination.ResolveSafeChildPath(name);
            // Copying onto the same physical path is a caller error.
            if (string.Equals(System.IO.Path.GetFullPath(Path), destPath, StringComparison.OrdinalIgnoreCase))
                throw new FileAlreadyExistsException($"Cannot copy directory \"{Path}\" onto itself.", Path);
            // Copying into a descendant would recurse into the growing tree.
            if (IsDescendantPath(destPath))
                throw new FileHubException($"Cannot copy directory \"{Path}\" into one of its descendants.");
        }

        // True when destFullPath lives strictly beneath this directory's own
        // path — used to reject move/copy of a directory into its own subtree.
        private bool IsDescendantPath(string destFullPath)
        {
            var source = System.IO.Path.GetFullPath(Path);
            var sep = System.IO.Path.DirectorySeparatorChar;
            var sourceWithSep = source.EndsWith(sep.ToString()) ? source : source + sep;
            return destFullPath.StartsWith(sourceWithSep, StringComparison.OrdinalIgnoreCase);
        }

        // === Async surface ===

        public override Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
            => Task.Run(() => Exists(), cancellationToken);

        public override Task<bool> ExistsAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() => Exists(name), cancellationToken);

        public override Task<bool> FileExistsAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() => FileExists(name), cancellationToken);

        public override Task<bool> DirectoryExistsAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() => DirectoryExists(name), cancellationToken);

        public override Task<FileEntry> CreateFileAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() => CreateFile(name), cancellationToken);

        public override Task<FileEntry> CreateFileAsync(string name, bool overwrite, CancellationToken cancellationToken = default)
            => Task.Run(() => CreateFile(name, overwrite), cancellationToken);

        public override Task<(FileEntry File, bool Exists)> TryOpenFileAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() =>
            {
                var exists = TryOpenFile(name, out var file);
                return (file, exists);
            }, cancellationToken);

        public override Task<FileEntry> OpenFileAsync(string name, bool createIfNotExists, CancellationToken cancellationToken = default)
            => Task.Run(() => OpenFile(name, createIfNotExists), cancellationToken);

        public override Task<DirectoryEntry> CreateDirectoryAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() => CreateDirectory(name), cancellationToken);

        public override Task<(DirectoryEntry Directory, bool Exists)> TryOpenDirectoryAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() =>
            {
                var exists = TryOpenDirectory(name, out var directory);
                return (directory, exists);
            }, cancellationToken);

        public override Task<DirectoryEntry> OpenDirectoryAsync(string name, bool createIfNotExists, CancellationToken cancellationToken = default)
            => Task.Run(() => OpenDirectory(name, createIfNotExists), cancellationToken);

        protected override Task<DirectoryEntry> OpenOrCreateChildDirectoryAsync(string segment, bool createIfNotExists, CancellationToken cancellationToken = default)
            => Task.Run(() => OpenOrCreateChildDirectory(segment, createIfNotExists), cancellationToken);

        public override Task DeleteAsync(bool recursive = false, CancellationToken cancellationToken = default)
            => Task.Run(() => Delete(recursive), cancellationToken);

        public override Task DeleteAsync(string name, bool recursive = false, CancellationToken cancellationToken = default)
            => Task.Run(() => Delete(name, recursive), cancellationToken);

        public override Task DeleteIfExistsAsync(string name, CancellationToken cancellationToken = default)
            => Task.Run(() => DeleteIfExists(name), cancellationToken);

        public override Task<DirectoryEntry> RenameAsync(string newName, CancellationToken cancellationToken = default)
            => Task.Run(() => Rename(newName), cancellationToken);

        public override Task<DirectoryEntry> MoveToAsync(DirectoryEntry directory, string name, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            ThrowIfReadOnly();
            return Task.Run(async () =>
            {
                var (moved, parent, leaf) = TryMoveInPlace(directory, name);
                if (moved != null)
                    return moved;

                // Merge, cross-volume or cross-driver: stream the tree (the
                // copy is cancellable between entries and chunks), then delete
                // the source.
                var copied = await CopyToAsync(parent, leaf, overwrite, cancellationToken).ConfigureAwait(false);

                // Point of no return: the copy landed, so the source delete
                // ignores the token and the move completes.
                DeleteSourceAfterCopy(copied);
                return copied;
            }, cancellationToken);
        }

        public override Task<DirectoryEntry> CopyToAsync(DirectoryEntry directory, string name, bool overwrite = false, CancellationToken cancellationToken = default)
            => CopyTreeAsync(directory, name, options: null, overwrite, progress: null, cancellationToken);

        public override Task<DirectoryEntry> CopyToAsync(DirectoryEntry directory, string name, DirectoryCopyOptions options, CancellationToken cancellationToken = default)
            => CopyTreeAsync(directory, name, options, options?.Overwrite ?? false, options?.Progress, cancellationToken);

        // The walk is cancellable between entries, and each file goes through
        // LocalFile.CopyToAsync, cancellable between chunks.
        private Task<DirectoryEntry> CopyTreeAsync(DirectoryEntry directory, string name, DirectoryCopyOptions options, bool overwrite, IProgress<TransferStatus> progress, CancellationToken cancellationToken)
            => Task.Run(async () =>
            {
                if (directory == null) throw new ArgumentNullException(nameof(directory));
                var metadata = MetadataFor(directory, options);
                if (directory is LocalDirectory localDir)
                    ThrowIfCopyIntoSelf(localDir, name);

                if (!overwrite && await directory.ExistsAsync(name, cancellationToken).ConfigureAwait(false))
                    throw new FileAlreadyExistsException(directory.CombineChildPath(name));

                var tree = progress == null ? null : new DirectoryCopyProgress(progress, MeasureTree(Path, cancellationToken));
                var newDir = await directory.CreateDirectoryAsync(name, cancellationToken).ConfigureAwait(false);
                await DirectoryTreeCopy.CopyContentsAsync(this, newDir, FileOptionsFor(overwrite, tree, metadata), tree, cancellationToken).ConfigureAwait(false);
                tree?.Complete();
                return newDir;
            }, cancellationToken);

        // Listings are materialized on the pool — the OS enumeration, the sort
        // and the slice (and, for directories, the per-child stat) never run on
        // the caller's thread — then handed out with a token check per item.
#if NET8_0_OR_GREATER
        public override async IAsyncEnumerable<FileEntry> GetFilesAsync(
            string searchPattern = "*",
            FileListOffset offset = default,
            int? limit = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ValidatePaging(limit);
            var names = await Task.Run(() => ListFileNames(searchPattern, offset, limit, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            foreach (var name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new LocalFile(this, name);
            }
        }

        public override IAsyncEnumerable<DirectoryEntry> GetDirectoriesAsync(
            string searchPattern = "*",
            CancellationToken cancellationToken = default)
            => GetDirectoriesAsync(searchPattern, default, null, cancellationToken);

        public override async IAsyncEnumerable<DirectoryEntry> GetDirectoriesAsync(
            string searchPattern,
            FileListOffset offset,
            int? limit = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ValidatePaging(limit);
            var directories = await Task.Run(() => ListDirectories(searchPattern, offset, limit, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            foreach (var directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return directory;
            }
        }
#else
        public override Task<IEnumerable<FileEntry>> GetFilesAsync(string searchPattern = "*", FileListOffset offset = default, int? limit = null, CancellationToken cancellationToken = default)
        {
            ValidatePaging(limit);
            // Materialized: a lazy sequence would put the I/O back on the enumerating thread.
            return Task.Run<IEnumerable<FileEntry>>(
                () => ListFileNames(searchPattern, offset, limit, cancellationToken)
                    .Select(name => (FileEntry)new LocalFile(this, name))
                    .ToList(),
                cancellationToken);
        }

        public override Task<IEnumerable<DirectoryEntry>> GetDirectoriesAsync(string searchPattern = "*", CancellationToken cancellationToken = default)
            => GetDirectoriesAsync(searchPattern, default, null, cancellationToken);

        public override Task<IEnumerable<DirectoryEntry>> GetDirectoriesAsync(string searchPattern, FileListOffset offset, int? limit = null, CancellationToken cancellationToken = default)
        {
            ValidatePaging(limit);
            return Task.Run<IEnumerable<DirectoryEntry>>(
                () => ListDirectories(searchPattern, offset, limit, cancellationToken),
                cancellationToken);
        }
#endif

        // Builds the entries inside the pool hop: the LocalDirectory
        // constructor stats the path.
        private List<DirectoryEntry> ListDirectories(string searchPattern, FileListOffset offset, int? limit, CancellationToken cancellationToken)
        {
            var directories = new List<DirectoryEntry>();
            foreach (var path in ListDirectoryPaths(searchPattern, offset, limit, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                directories.Add(new LocalDirectory(path, RootPath, this));
            }
            return directories;
        }

        // === Helpers ===

        /// <summary>
        /// Resolves a sandbox-safe absolute path for a child entry and verifies
        /// it stays inside the hub root. Exposed so sibling types in the Local
        /// driver (e.g. <see cref="LocalFile"/>) can reuse the sandbox check
        /// without duplicating the root-containment logic.
        /// </summary>
        internal string ResolveSafeChildPath(string childName) => ResolveSafePath(childName);

        /// <summary>
        /// Local paths use the OS-native separator, so combine with
        /// <see cref="System.IO.Path"/> rather than the base <c>/</c> join.
        /// (<c>Path.Combine</c> — <c>Path.Join</c> isn't available on
        /// netstandard2.0 — is equivalent for a leaf name.)
        /// </summary>
        protected internal override string CombineChildPath(string name)
            => System.IO.Path.Combine(Path, name);

        private static bool ShouldSkipLink(FileSystemInfo info)
        {
            return (info.Attributes & FileAttributes.ReparsePoint) != 0;
        }

        private static string GetDirectoryName(string path)
        {
            path = path.TrimEnd('/', '\\');
            int index = path.LastIndexOfAny(new[] { '/', '\\' });
            return index == -1 ? path : path.Substring(index + 1);
        }
    }
}
