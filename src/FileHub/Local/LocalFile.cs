using System;
using System.IO;
#if NET8_0_OR_GREATER
using System.Runtime.Versioning;
#endif
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FileHub.Local
{
    public class LocalFile : FileEntry
    {
        public override string Path => System.IO.Path.Combine(Parent.Path, Name);
        public override DirectoryEntry Parent { get; }

        public override long Length => new FileInfo(Path).Length;
        public override DateTime CreationTimeUtc => new FileInfo(Path).CreationTimeUtc;
        public override DateTime LastWriteTimeUtc => new FileInfo(Path).LastWriteTimeUtc;

        internal LocalFile(DirectoryEntry parent, string name) : base(name)
        {
            Parent = parent;
        }

        /// <summary>
        /// Create a <see cref="LocalFile"/> reference pointing at <paramref name="fileName"/>
        /// inside <paramref name="directory"/>. The file itself is not created on
        /// disk — call <see cref="FileEntry.SetText(string, System.Text.Encoding, FileWriteOptions)"/>, <see cref="FileEntry.SetBytes(byte[], FileWriteOptions)"/> or
        /// <see cref="FileEntry.GetWriteStream(FileWriteOptions)"/> to materialise it, or <see cref="Exists"/>
        /// to test whether it already exists.
        /// </summary>
        /// <remarks>
        /// This is the only way to construct a <see cref="LocalFile"/> outside of
        /// the driver — it always anchors the file to a <see cref="LocalDirectory"/>
        /// so the hub's sandbox root travels with the reference via the parent
        /// chain. Raw disk paths are deliberately not accepted.
        /// </remarks>
        public LocalFile(LocalDirectory directory, string fileName) : base(fileName)
        {
            if (directory == null) throw new ArgumentNullException(nameof(directory));
            PathUtil.ValidateLocalName(fileName);
            Parent = directory;
        }

        public override bool Exists() => File.Exists(Path);

        public override void Delete()
        {
            ThrowIfReadOnly();
            try
            {
                File.Delete(Path);
            }
            catch (DirectoryNotFoundException)
            {
                // Parent directory gone — nothing to delete. Deletion is idempotent.
            }
            catch (IOException ex)
            {
                // Never leak raw System.IO exceptions to callers.
                throw new FileHubException($"Failed to delete \"{Path}\".", ex);
            }
        }

        // 80 KB keeps each buffered FileStream read/write a single overlapped
        // I/O request; larger transfers bypass the buffer entirely.
        private const int StreamBufferSize = 81920;

        public override Stream GetReadStream()
        {
            // FileOptions.Asynchronous binds the handle to overlapped I/O so
            // ReadAsync is truly asynchronous instead of a sync read queued on
            // a thread-pool thread — without it, concurrent copies pin one
            // pool thread each and starve the pool under load.
            return new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                StreamBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }

        // StreamPreference is ignored: disk writes stream straight to the file, so
        // there is no single-request vs multipart distinction to honor.
        public override Stream GetWriteStream(FileWriteOptions options = null)
        {
            ThrowIfReadOnly();
            return new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.None,
                StreamBufferSize, FileOptions.Asynchronous);
        }

        public override FileEntry Rename(string newName)
        {
            ThrowIfReadOnly();
            NestedPath.EnsureLeaf(newName);

            PathUtil.ValidateLocalName(newName);
            var newPath = ((LocalDirectory)Parent).ResolveSafeChildPath(newName);

            // Rename never overwrites — a name already taken is an error.
            if (File.Exists(newPath) || Directory.Exists(newPath))
                throw new FileAlreadyExistsException(newPath);

            try
            {
                File.Move(Path, newPath);
            }
            catch (IOException ex)
            {
                // Never leak raw System.IO exceptions. A target that appeared
                // between the check and the move surfaces as the library's
                // conflict exception; anything else as a generic FileHubException.
                if (File.Exists(newPath) || Directory.Exists(newPath))
                    throw new FileAlreadyExistsException(newPath);
                throw new FileHubException($"Failed to rename \"{Path}\" to \"{newName}\".", ex);
            }

            Name = newName;
            return this;
        }

        public override FileEntry MoveTo(DirectoryEntry directory, string name, IProgress<TransferStatus> progress = null, bool overwrite = false)
        {
            ThrowIfReadOnly();

            if (directory is LocalDirectory localDir)
            {
                var (moved, target, leaf) = MoveWithinLocal(localDir, name, progress, overwrite, CancellationToken.None);
                if (moved != null)
                    return moved;
                directory = target;
                name = leaf;
            }

            return MoveAcrossDrivers(directory, name, progress, overwrite);
        }

        // Shared by MoveTo and MoveToAsync. Moves with the system's own call
        // where that is the whole job, and returns Moved == null where the
        // library has to copy and delete itself (CopyTo/CopyToAsync into
        // (Directory, Leaf)):
        //  - Windows: MoveFileWithProgress. A rename inside one volume; across
        //    volumes the system copies and deletes, with progress and cancel.
        //  - elsewhere: rename/link. They refuse to cross file systems, and
        //    the library's copy takes over from there.
        //  - with a progress sink inside one volume, everywhere: the bytes are
        //    copied, so the sink sees them go as it does for a copy.
        private (FileEntry Moved, LocalDirectory Directory, string Leaf) MoveWithinLocal(
            LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite,
            CancellationToken cancellationToken)
        {
            if (NestedPath.HasSeparator(name))
            {
                if (NestedPath.TrySplitLeaf(name, out var subPath, out var leaf))
                    return MoveWithinLocal((LocalDirectory)localDir.CreateDirectory(subPath), leaf, progress, overwrite, cancellationToken);
                name = leaf;
            }

            PathUtil.ValidateLocalName(name);
            var destPath = localDir.ResolveSafeChildPath(name);
            var sourcePath = System.IO.Path.GetFullPath(Path);

            // Moving onto the same physical path is a caller error — refuse
            // it explicitly. Silently succeeding would hide the mistake.
            if (string.Equals(sourcePath, destPath, StringComparison.OrdinalIgnoreCase))
                throw new FileAlreadyExistsException($"Cannot move \"{Path}\" onto itself.", destPath);

            // Path roots tell volumes apart on Windows (drive letters, UNC
            // shares). On Unix every path shares "/": there the answer comes
            // from the move itself (see UnixFileMove).
            var acrossVolumes = !string.Equals(System.IO.Path.GetPathRoot(sourcePath), System.IO.Path.GetPathRoot(destPath),
                StringComparison.OrdinalIgnoreCase);
            if (progress != null && !(IsWindows && acrossVolumes))
                return (null, localDir, name);

            if (File.Exists(destPath) || Directory.Exists(destPath))
            {
                if (!overwrite)
                    throw new FileAlreadyExistsException(destPath);
                // A file must never replace a directory — mirror
                // System.IO.File.Move, which refuses this regardless of
                // overwrite rather than recursively wiping the folder.
                if (Directory.Exists(destPath))
                    throw new FileHubException($"Cannot overwrite directory \"{destPath}\" with the file \"{Path}\".");
            }

            try
            {
                if (IsWindows)
                    WindowsFileMove.Move(sourcePath, destPath, overwrite, acrossVolumes, progress, cancellationToken);
                else if (UnixFileMove.Move(sourcePath, destPath, overwrite) == UnixFileMove.Outcome.CrossDevice)
                    return (null, localDir, name);
            }
            catch (IOException ex) when (!(ex is FileHubException))
            {
                if (!overwrite && (File.Exists(destPath) || Directory.Exists(destPath)))
                    throw new FileAlreadyExistsException(destPath);
                throw new FileHubException($"Failed to move \"{Path}\" to \"{destPath}\".", ex);
            }

            return (new LocalFile(localDir, name), null, null);
        }

        // Cross-driver move: copy the bytes, then delete the source. The copy
        // runs first so a failure leaves the original intact; a delete that
        // fails after a good copy surfaces as PartialMoveException instead of
        // pretending the move fully succeeded or fully failed.
        private FileEntry MoveAcrossDrivers(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite)
        {
            var newFile = CopyTo(directory, name, progress, overwrite);
            DeleteSourceAfterCopy(newFile);
            return newFile;
        }

        private async Task<FileEntry> MoveAcrossDriversAsync(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite, CancellationToken cancellationToken)
        {
            var newFile = await CopyToAsync(directory, name, progress, overwrite, cancellationToken).ConfigureAwait(false);
            // Point of no return: the copy landed, so the delete ignores the
            // token — a late cancel must not turn a finished copy into a
            // partial move. Already on a pool thread, so it runs inline.
            DeleteSourceAfterCopy(newFile);
            return newFile;
        }

        private void DeleteSourceAfterCopy(FileEntry newFile)
        {
            try
            {
                DeleteMovedSource();
            }
            catch (FileNotFoundException)
            {
                // Source already gone — move is effectively complete.
            }
            catch (Exception ex)
            {
                throw new PartialMoveException(
                    $"File was copied to \"{newFile.Path}\" but the original at \"{Path}\" could not be deleted. " +
                    "The move is partial — remove the source manually.",
                    sourcePath: Path,
                    destinationPath: newFile.Path,
                    innerException: ex);
            }
        }

        // Windows will not delete a file that has the read-only attribute. A
        // rename moves such a file all the same, and so does File.Move across
        // volumes, so a move that had to copy the bytes must not stop at it:
        // the attribute is lifted for the delete and put back if the delete
        // fails for another reason.
        private void DeleteMovedSource()
        {
            try
            {
                Delete();
                return;
            }
            catch (UnauthorizedAccessException) when (IsWindows && HasReadOnlyAttribute())
            {
            }

            var attributes = File.GetAttributes(Path);
            File.SetAttributes(Path, attributes & ~FileAttributes.ReadOnly);
            try
            {
                Delete();
            }
            catch
            {
                try { File.SetAttributes(Path, attributes); } catch { /* best effort */ }
                throw;
            }
        }

        private bool HasReadOnlyAttribute()
        {
            try { return (File.GetAttributes(Path) & FileAttributes.ReadOnly) != 0; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // Local→Local copies carry what File.Copy carries besides the bytes:
        // on Windows through CopyFileEx (see WindowsFileCopy), elsewhere
        // through the stream pipeline shared with CopyToAsync (see CopyTraits).
        // A cross-driver destination falls back to the stream-based base copy.
        public override FileEntry CopyTo(DirectoryEntry directory, string name, IProgress<TransferStatus> progress = null, bool overwrite = false)
        {
            if (directory is LocalDirectory localDir)
                return CopyWithinLocal(localDir, name, progress, overwrite);

            return base.CopyTo(directory, name, progress, overwrite);
        }

        // Sync twin of CopyWithinLocalAsync — keep the two in step.
        private FileEntry CopyWithinLocal(LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite)
        {
            var (target, leaf, destPath) = ResolveLocalCopyTarget(localDir, name, overwrite);
            if (IsWindows)
                return CopyWithCopyFileEx(target, leaf, destPath, overwrite, progress, CancellationToken.None);
#if NET8_0_OR_GREATER
            // macOS: File.Copy clones the file where the volume allows it and
            // carries all its metadata. Without a progress sink a synchronous
            // copy gives up nothing by using it.
            if (progress == null && OperatingSystem.IsMacOS())
                return CopyWithFileCopy(target, leaf, destPath, overwrite);
#else
            // netstandard2.0 has no API for the Unix permission bits, so the
            // stream pipeline cannot carry them. File.Copy does, and without a
            // progress sink a synchronous copy gives up nothing by using it.
            if (progress == null)
                return CopyWithFileCopy(target, leaf, destPath, overwrite);
#endif
            CopyTraits traits;

            try
            {
                // Source first: a missing source must not leave an empty
                // destination behind.
                using (var source = GetReadStream())
                {
                    traits = ReadCopyTraits();
                    var destination = OpenCopyDestination(destPath, overwrite, traits);
                    try
                    {
                        ApplyPermissionBits(destPath, traits);
                        CarryPlatformMetadata(source, destination);
                        if (progress == null)
                            source.CopyTo(destination, ReadBufferSize);
                        else
                            CopyWithProgress(source, destination, progress);
                        destination.Dispose();
                    }
                    catch
                    {
                        destination.Dispose();
                        DeletePartialCopy(destPath);
                        throw;
                    }
                }
            }
            catch (IOException ex) when (!(ex is FileHubException))
            {
                throw CopyFailed(destPath, ex);
            }

            PreserveLastWriteTime(destPath, traits.LastWriteUtc);
            return new LocalFile(target, leaf);
        }

        // Windows: every Local→Local copy is one CopyFileEx call, sync or
        // async, with or without a progress sink. It blocks the calling
        // thread — CopyFileEx has no overlapped form — and observes the token
        // after every chunk.
#if NET8_0_OR_GREATER
        [SupportedOSPlatform("windows")]
#endif
        private FileEntry CopyWithCopyFileEx(LocalDirectory target, string leaf, string destPath, bool overwrite,
            IProgress<TransferStatus> progress, CancellationToken cancellationToken)
        {
            try
            {
                WindowsFileCopy.Copy(Path, destPath, overwrite, progress, cancellationToken);
            }
            catch (IOException ex) when (!(ex is FileHubException))
            {
                if (!overwrite && (File.Exists(destPath) || Directory.Exists(destPath)))
                    throw new FileAlreadyExistsException(destPath);
                throw CopyFailed(destPath, ex);
            }

            return new LocalFile(target, leaf);
        }

        private FileEntry CopyWithFileCopy(LocalDirectory target, string leaf, string destPath, bool overwrite)
        {
            try
            {
                File.Copy(Path, destPath, overwrite);
            }
            catch (IOException ex) when (!(ex is FileHubException))
            {
                if (!overwrite && (File.Exists(destPath) || Directory.Exists(destPath)))
                    throw new FileAlreadyExistsException(destPath);
                throw CopyFailed(destPath, ex);
            }

            return new LocalFile(target, leaf);
        }

        // Preamble shared by every Local→Local copy, sync and async: resolves a
        // nested target (creating its parent directory) and refuses a copy onto
        // the file itself — an overwriting copy would otherwise clear the target,
        // i.e. delete the source, before reading it — or onto a directory, which
        // a file must never replace (mirrors MoveTo).
        private (LocalDirectory Directory, string Leaf, string DestPath) ResolveLocalCopyTarget(LocalDirectory localDir, string name, bool overwrite)
        {
            if (NestedPath.HasSeparator(name))
            {
                if (NestedPath.TrySplitLeaf(name, out var subPath, out var leaf))
                    return ResolveLocalCopyTarget((LocalDirectory)localDir.CreateDirectory(subPath), leaf, overwrite);
                name = leaf;
            }

            PathUtil.ValidateLocalName(name);
            var destPath = localDir.ResolveSafeChildPath(name);

            // Copying onto the same physical path is a caller error — refuse it
            // explicitly: opening the destination would truncate the source.
            if (string.Equals(System.IO.Path.GetFullPath(Path), destPath, StringComparison.OrdinalIgnoreCase))
                throw new FileAlreadyExistsException($"Cannot copy \"{Path}\" onto itself.", destPath);

            if (Directory.Exists(destPath))
            {
                if (!overwrite)
                    throw new FileAlreadyExistsException(destPath);
                throw new FileHubException($"Cannot overwrite directory \"{destPath}\" with the file \"{Path}\".");
            }

            if (!overwrite && File.Exists(destPath))
                throw new FileAlreadyExistsException(destPath);

            return (localDir, name, destPath);
        }

        // === Async surface ===
        // Same policy as LocalDirectory: every async member hops to the thread
        // pool first, so neither the metadata calls nor the synchronous parts of
        // a stream pipeline (the open, a write that extends the file — which
        // Windows completes synchronously even on an overlapped handle — the
        // final flush) ever run on the caller's thread. The bytes themselves
        // move with overlapped I/O, and the token is honored between chunks.

        public override Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
            => Task.Run(() => Exists(), cancellationToken);

        public override Task<Stream> GetReadStreamAsync(CancellationToken cancellationToken = default)
            => Task.Run(() => GetReadStream(), cancellationToken);

        public override Task<Stream> GetWriteStreamAsync(FileWriteOptions options = null, CancellationToken cancellationToken = default)
            => Task.Run(() => GetWriteStream(options), cancellationToken);

        public override Task<string> ReadAllTextAsync(Encoding encoding, CancellationToken cancellationToken = default)
            => Task.Run(() => base.ReadAllTextAsync(encoding, cancellationToken), cancellationToken);

        public override Task<byte[]> ReadAllBytesAsync(CancellationToken cancellationToken = default)
            => Task.Run(() => base.ReadAllBytesAsync(cancellationToken), cancellationToken);

        public override Task SetTextAsync(string content, Encoding encoding = null, FileWriteOptions options = null, CancellationToken cancellationToken = default)
            => Task.Run(() => base.SetTextAsync(content, encoding, options, cancellationToken), cancellationToken);

        public override Task SetBytesAsync(byte[] buffer, FileWriteOptions options = null, CancellationToken cancellationToken = default)
            => Task.Run(() => base.SetBytesAsync(buffer, options, cancellationToken), cancellationToken);

        public override Task CopyFromStreamAsync(Stream source, FileWriteOptions options = null, IProgress<TransferStatus> progress = null, CancellationToken cancellationToken = default)
            => Task.Run(() => base.CopyFromStreamAsync(source, options, progress, cancellationToken), cancellationToken);

        public override Task CopyToStreamAsync(Stream destination, IProgress<TransferStatus> progress = null, CancellationToken cancellationToken = default)
            => Task.Run(() => base.CopyToStreamAsync(destination, progress, cancellationToken), cancellationToken);

        public override Task DeleteAsync(CancellationToken cancellationToken = default)
            => Task.Run(() => Delete(), cancellationToken);

        public override Task<FileEntry> RenameAsync(string newName, CancellationToken cancellationToken = default)
            => Task.Run(() => Rename(newName), cancellationToken);

        public override Task<FileEntry> MoveToAsync(DirectoryEntry directory, string name, IProgress<TransferStatus> progress = null, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            ThrowIfReadOnly();
            return Task.Run(() =>
            {
                if (directory is LocalDirectory localDir)
                {
                    // Already on a pool thread, so a move the system has to
                    // carry out as a copy blocks it inline.
                    var (moved, target, leaf) = MoveWithinLocal(localDir, name, progress, overwrite, cancellationToken);
                    if (moved != null)
                        return Task.FromResult(moved);
                    return MoveAcrossDriversAsync(target, leaf, progress, overwrite, cancellationToken);
                }

                return MoveAcrossDriversAsync(directory, name, progress, overwrite, cancellationToken);
            }, cancellationToken);
        }

        public override Task<FileEntry> CopyToAsync(DirectoryEntry directory, string name, IProgress<TransferStatus> progress = null, bool overwrite = false, CancellationToken cancellationToken = default)
        {
            if (directory is LocalDirectory localDir)
                return Task.Run(() => CopyWithinLocalAsync(localDir, name, progress, overwrite, cancellationToken), cancellationToken);

            return Task.Run(() => base.CopyToAsync(directory, name, progress, overwrite, cancellationToken), cancellationToken);
        }

        // Local→Local copy on the pool: one resolve, then a copy that can be
        // canceled between chunks and leaves no partial destination behind on
        // cancel or failure. On Windows that is CopyFileEx; elsewhere an
        // overlapped stream copy that carries the traits File.Copy does (see
        // CopyTraits). Unlike the generic base copy it never pre-creates the
        // destination and never deletes it to "make room".
        private async Task<FileEntry> CopyWithinLocalAsync(LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite, CancellationToken cancellationToken)
        {
            var (target, leaf, destPath) = ResolveLocalCopyTarget(localDir, name, overwrite);
            // Already on a pool thread, so the blocking call runs inline.
            if (IsWindows)
                return CopyWithCopyFileEx(target, leaf, destPath, overwrite, progress, cancellationToken);
#if !NET8_0_OR_GREATER
            // Here File.Copy costs the overlapped I/O and the cancel between
            // chunks, so it is used only where the pipeline would leave the
            // copy readable by more users than its source: without a progress
            // sink, this build has no other way to carry the Unix permission
            // bits. Already on a pool thread, so it runs inline; the token is
            // honored up front.
            if (progress == null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CopyWithFileCopy(target, leaf, destPath, overwrite);
            }
#endif
            CopyTraits traits;

            try
            {
                // Source first: a missing source must not leave an empty
                // destination behind.
                using (var source = GetReadStream())
                {
                    traits = ReadCopyTraits();
                    var destination = OpenCopyDestination(destPath, overwrite, traits);
                    try
                    {
                        ApplyPermissionBits(destPath, traits);
                        CarryPlatformMetadata(source, destination);
                        if (progress == null)
                            await source.CopyToAsync(destination, ReadBufferSize, cancellationToken).ConfigureAwait(false);
                        else
                            await CopyWithProgressAsync(source, destination, progress, cancellationToken).ConfigureAwait(false);
#if NET8_0_OR_GREATER
                        await destination.DisposeAsync().ConfigureAwait(false);
#else
                        // No Stream.DisposeAsync here. The destination is
                        // unbuffered (see OpenCopyDestination), so every chunk
                        // already went through WriteAsync and this only
                        // releases the handle.
                        destination.Dispose();
#endif
                    }
                    catch
                    {
                        destination.Dispose();
                        DeletePartialCopy(destPath);
                        throw;
                    }
                }
            }
            catch (IOException ex) when (!(ex is FileHubException))
            {
                throw CopyFailed(destPath, ex);
            }

            PreserveLastWriteTime(destPath, traits.LastWriteUtc);
            return new LocalFile(target, leaf);
        }

        // Never leak raw System.IO exceptions to callers.
        private FileHubException CopyFailed(string destPath, IOException ex)
            => new FileHubException($"Failed to copy \"{Path}\" to \"{destPath}\".", ex);

        private static void DeletePartialCopy(string destPath)
        {
            try { File.Delete(destPath); } catch { /* best effort cleanup */ }
        }

        private static void PreserveLastWriteTime(string destPath, DateTime lastWriteUtc)
        {
            try { File.SetLastWriteTimeUtc(destPath, lastWriteUtc); }
            catch (IOException) { /* best effort */ }
            catch (UnauthorizedAccessException) { /* best effort */ }
        }

        // What the stream pipeline carries besides the bytes, as File.Copy does
        // on Unix: the last write time and the permission bits (and, on macOS,
        // what CarryPlatformMetadata adds). Without the bits a copy silently
        // becomes more visible than its source — a 0600 file readable by every
        // user. Windows copies never get here: CopyFileEx carries all that a
        // file has.
        private readonly struct CopyTraits
        {
#if NET8_0_OR_GREATER
            public CopyTraits(DateTime lastWriteUtc, UnixFileMode permissionBits)
            {
                LastWriteUtc = lastWriteUtc;
                PermissionBits = permissionBits;
            }

            public UnixFileMode PermissionBits { get; }
#else
            public CopyTraits(DateTime lastWriteUtc) => LastWriteUtc = lastWriteUtc;
#endif

            public DateTime LastWriteUtc { get; }
        }

#if NET8_0_OR_GREATER
        // rwx for user, group and other — not setuid, setgid or the sticky bit,
        // which File.Copy does not carry either.
        private const UnixFileMode CarriedPermissionBits =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        [SupportedOSPlatformGuard("windows")]
        private static bool IsWindows => OperatingSystem.IsWindows();
#else
        private static readonly bool IsWindows = System.IO.Path.DirectorySeparatorChar == '\\';
#endif

#if NET8_0_OR_GREATER
        [UnsupportedOSPlatform("windows")]
#endif
        private CopyTraits ReadCopyTraits()
        {
            var lastWriteUtc = File.GetLastWriteTimeUtc(Path);
#if NET8_0_OR_GREATER
            return new CopyTraits(lastWriteUtc, File.GetUnixFileMode(Path) & CarriedPermissionBits);
#else
            return new CopyTraits(lastWriteUtc);
#endif
        }

        // Runs before the first byte is written, so the content never sits in a
        // file more open than its source. A new destination is already created
        // with these bits (see OpenCopyDestination), but the umask filters that
        // request and an overwritten file keeps the mode it had.
#if NET8_0_OR_GREATER
        [UnsupportedOSPlatform("windows")]
#endif
        private static void ApplyPermissionBits(string destPath, CopyTraits traits)
        {
#if NET8_0_OR_GREATER
            try { File.SetUnixFileMode(destPath, traits.PermissionBits); }
            catch (UnauthorizedAccessException)
            {
                // An existing destination owned by someone else: its mode is
                // not ours to change. File.Copy keeps going here as well.
            }
#endif
        }

        // What the system keeps for a file beyond the permission bits, where
        // its own copy carries that too: on macOS the extended attributes and
        // the access control list. Like the bits, it goes in before the first
        // byte. Best effort, as the write time: a volume that cannot hold it
        // still gets the content.
        private static void CarryPlatformMetadata(Stream source, Stream destination)
        {
#if NET8_0_OR_GREATER
            if (OperatingSystem.IsMacOS() && source is FileStream from && destination is FileStream to)
                MacFileMetadata.TryCopy(from.SafeFileHandle, to.SafeFileHandle);
#endif
        }

        // The copy loops already write whole chunks, so a FileStream buffer
        // would only ever hold the last, short one — and hand it to the closing
        // Dispose, which netstandard2.0 can only run synchronously. 1 turns the
        // buffer off (not every runtime accepts 0): each chunk goes straight to
        // the file through Write/WriteAsync and closing has nothing to write.
        private const int UnbufferedStream = 1;

        // CreateNew makes "must not exist" atomic for overwrite: false; a file
        // that appeared since the preamble surfaces as the conflict exception
        // and is never touched by the partial-copy cleanup.
#if NET8_0_OR_GREATER
        [UnsupportedOSPlatform("windows")]
#endif
        private static Stream OpenCopyDestination(string destPath, bool overwrite, CopyTraits traits)
        {
            try
            {
#if NET8_0_OR_GREATER
                return new FileStream(destPath, new FileStreamOptions
                {
                    Mode = overwrite ? FileMode.Create : FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = UnbufferedStream,
                    Options = FileOptions.Asynchronous,
                    // Created with the source's bits, never the process default.
                    UnixCreateMode = traits.PermissionBits,
                });
#else
                return new FileStream(destPath, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, UnbufferedStream, FileOptions.Asynchronous);
#endif
            }
            catch (IOException) when (!overwrite && (File.Exists(destPath) || Directory.Exists(destPath)))
            {
                throw new FileAlreadyExistsException(destPath);
            }
        }

        private static void CopyWithProgress(Stream source, Stream destination, IProgress<TransferStatus> progress)
        {
            var total = source.Length;
            var buffer = new byte[ReadBufferSize];
            long transferred = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                destination.Write(buffer, 0, read);
                transferred += read;
                progress.Report(new TransferStatus(transferred, total));
            }
        }

        private static async Task CopyWithProgressAsync(Stream source, Stream destination, IProgress<TransferStatus> progress, CancellationToken cancellationToken)
        {
            var total = source.Length;
            var buffer = new byte[ReadBufferSize];
            long transferred = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                transferred += read;
                progress.Report(new TransferStatus(transferred, total));
            }
        }
    }
}
