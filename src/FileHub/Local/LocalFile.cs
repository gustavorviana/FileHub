using System;
using System.IO;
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
                var (moved, target, leaf) = MoveWithinLocal(localDir, name, progress, overwrite);
                if (moved != null)
                    return moved;
                directory = target;
                name = leaf;
            }

            return MoveAcrossDrivers(directory, name, progress, overwrite);
        }

        // Shared by MoveTo and MoveToAsync. File.Move is only used as a rename —
        // same volume, no progress sink — where no bytes move. Every move that
        // has to transfer data returns Moved == null and goes through the
        // library's own copy (CopyTo/CopyToAsync) + delete into (Directory,
        // Leaf), so a move carries what a copy carries: progress reports,
        // cancellation between chunks in the async path, the file's traits.
        private (FileEntry Moved, LocalDirectory Directory, string Leaf) MoveWithinLocal(
            LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite)
        {
            if (NestedPath.HasSeparator(name))
            {
                if (NestedPath.TrySplitLeaf(name, out var subPath, out var leaf))
                    return MoveWithinLocal((LocalDirectory)localDir.CreateDirectory(subPath), leaf, progress, overwrite);
                name = leaf;
            }

            PathUtil.ValidateLocalName(name);
            var destPath = localDir.ResolveSafeChildPath(name);
            var sourcePath = System.IO.Path.GetFullPath(Path);

            // Moving onto the same physical path is a caller error — refuse
            // it explicitly. Silently succeeding would hide the mistake, and
            // "clearing the target" below would delete the source before the
            // File.Move, losing the file.
            if (string.Equals(sourcePath, destPath, StringComparison.OrdinalIgnoreCase))
                throw new FileAlreadyExistsException($"Cannot move \"{Path}\" onto itself.", destPath);

            // Path roots tell volumes apart on Windows (drive letters, UNC
            // shares). On Unix every path shares "/", so a move across mounts
            // still reaches File.Move, which copies internally on EXDEV.
            var crossVolume = !string.Equals(System.IO.Path.GetPathRoot(sourcePath), System.IO.Path.GetPathRoot(destPath),
                StringComparison.OrdinalIgnoreCase);
            if (progress != null || crossVolume)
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
                // File.Move has no overwrite overload on netstandard2.0,
                // so clear the existing target first.
                if (File.Exists(destPath))
                    File.Delete(destPath);
                File.Move(Path, destPath);
            }
            catch (IOException ex)
            {
                if (File.Exists(destPath) || Directory.Exists(destPath))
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
                Delete();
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

        // Local→Local copies carry what File.Copy carries besides the bytes (see
        // CopyTraits), whether File.Copy itself or the stream pipeline shared
        // with CopyToAsync moves them. A cross-driver destination falls back to
        // the stream-based base copy.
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
            // Without a progress sink a synchronous copy gives up nothing by
            // letting the OS do it, and File.Copy carries what the stream
            // pipeline cannot: on Windows the alternate data streams (the
            // Zone.Identifier mark among them), on netstandard2.0 the Unix
            // permission bits, which that build has no API for. net8.0 on Unix
            // stays on the pipeline, which carries the bits itself.
#if NET8_0_OR_GREATER
            if (progress == null && OperatingSystem.IsWindows())
#else
            if (progress == null)
#endif
                return CopyWithFileCopy(target, leaf, destPath, overwrite);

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
            PreserveAttributes(destPath, traits);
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
                    var (moved, target, leaf) = MoveWithinLocal(localDir, name, progress, overwrite);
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

        // Local→Local copy on the pool: one resolve, then an overlapped stream
        // copy that can be canceled between chunks. Unlike the generic base copy
        // it never pre-creates the destination, never deletes it to "make room",
        // and removes a partial destination on cancel or failure (as CopyFileEx
        // does). The traits File.Copy carries are carried here too (see
        // CopyTraits).
        private async Task<FileEntry> CopyWithinLocalAsync(LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite, CancellationToken cancellationToken)
        {
            var (target, leaf, destPath) = ResolveLocalCopyTarget(localDir, name, overwrite);
#if !NET8_0_OR_GREATER
            // Here File.Copy costs the overlapped I/O and the cancel between
            // chunks, so it is used only where the pipeline would leave the
            // copy readable by more users than its source: on Unix, where this
            // build has no other way to carry the permission bits. Already on a
            // pool thread, so it runs inline; the token is honored up front.
            if (progress == null && !IsWindows)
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
            PreserveAttributes(destPath, traits);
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

        // What a Local→Local copy carries besides the bytes, as File.Copy does:
        // the last write time, the Windows attributes and the Unix permission
        // bits. Without the last two a copy silently becomes more visible than
        // its source — a 0600 file readable by every user, a hidden or
        // read-only file an ordinary one.
        private readonly struct CopyTraits
        {
            public CopyTraits(DateTime lastWriteUtc, FileAttributes attributes)
            {
                LastWriteUtc = lastWriteUtc;
                Attributes = attributes;
#if NET8_0_OR_GREATER
                PermissionBits = null;
#endif
            }

            public DateTime LastWriteUtc { get; }

            // Read on Windows only; elsewhere .NET derives them from the mode.
            public FileAttributes Attributes { get; }

#if NET8_0_OR_GREATER
            public CopyTraits(DateTime lastWriteUtc, UnixFileMode permissionBits)
            {
                LastWriteUtc = lastWriteUtc;
                Attributes = default;
                PermissionBits = permissionBits;
            }

            // Null on Windows.
            public UnixFileMode? PermissionBits { get; }
#endif
        }

        // The attributes File.Copy carries. It marks every copy Archive and
        // leaves NotContentIndexed to the destination directory; the rest of
        // FileAttributes describes how the file is stored (compressed, sparse,
        // reparse point…).
        private const FileAttributes CarriedAttributes =
            FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;

#if NET8_0_OR_GREATER
        // rwx for user, group and other — not setuid, setgid or the sticky bit,
        // which File.Copy does not carry either.
        private const UnixFileMode CarriedPermissionBits =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
#else
        private static readonly bool IsWindows = System.IO.Path.DirectorySeparatorChar == '\\';
#endif

        private CopyTraits ReadCopyTraits()
        {
            var lastWriteUtc = File.GetLastWriteTimeUtc(Path);
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
                return new CopyTraits(lastWriteUtc, File.GetUnixFileMode(Path) & CarriedPermissionBits);
            return new CopyTraits(lastWriteUtc, File.GetAttributes(Path));
#else
            return new CopyTraits(lastWriteUtc, IsWindows ? File.GetAttributes(Path) : default(FileAttributes));
#endif
        }

        // Runs before the first byte is written, so the content never sits in a
        // file more open than its source. A new destination is already created
        // with these bits (see OpenCopyDestination), but the umask filters that
        // request and an overwritten file keeps the mode it had.
        private static void ApplyPermissionBits(string destPath, CopyTraits traits)
        {
#if NET8_0_OR_GREATER
            if (OperatingSystem.IsWindows() || !(traits.PermissionBits is UnixFileMode bits))
                return;

            try { File.SetUnixFileMode(destPath, bits); }
            catch (UnauthorizedAccessException)
            {
                // An existing destination owned by someone else: its mode is
                // not ours to change. File.Copy keeps going here as well.
            }
#endif
        }

        // Last step of a copy: a read-only destination could no longer have its
        // write time set on .NET Framework.
        private static void PreserveAttributes(string destPath, CopyTraits traits)
        {
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows()) return;
#else
            if (!IsWindows) return;
#endif
            try
            {
                var current = File.GetAttributes(destPath);
                var wanted = traits.Attributes & CarriedAttributes;
                if ((current & CarriedAttributes) != wanted)
                    File.SetAttributes(destPath, (current & ~CarriedAttributes) | wanted);
            }
            catch (IOException) { /* best effort, as the write time */ }
            catch (UnauthorizedAccessException) { /* best effort, as the write time */ }
        }

        // The copy loops already write whole chunks, so a FileStream buffer
        // would only ever hold the last, short one — and hand it to the closing
        // Dispose, which netstandard2.0 can only run synchronously. 1 turns the
        // buffer off (0 is rejected by .NET Framework): each chunk goes straight
        // to the file through Write/WriteAsync and closing has nothing to write.
        // The one exception is .NET Framework, where a buffer of 1 still keeps a
        // chunk of exactly one byte; that runtime cannot drain it asynchronously
        // either (its FlushAsync writes the buffer inline).
        private const int UnbufferedStream = 1;

        // CreateNew makes "must not exist" atomic for overwrite: false; a file
        // that appeared since the preamble surfaces as the conflict exception
        // and is never touched by the partial-copy cleanup.
        private static Stream OpenCopyDestination(string destPath, bool overwrite, CopyTraits traits)
        {
            try
            {
#if NET8_0_OR_GREATER
                var options = new FileStreamOptions
                {
                    Mode = overwrite ? FileMode.Create : FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = UnbufferedStream,
                    Options = FileOptions.Asynchronous,
                };
                // Created with the source's bits, never the process default.
                if (!OperatingSystem.IsWindows() && traits.PermissionBits is UnixFileMode bits)
                    options.UnixCreateMode = bits;
                return new FileStream(destPath, options);
#else
                return new FileStream(destPath, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, UnbufferedStream, FileOptions.Asynchronous);
#endif
            }
            catch (IOException) when (!overwrite && (File.Exists(destPath) || Directory.Exists(destPath)))
            {
                throw new FileAlreadyExistsException(destPath);
            }
            catch (UnauthorizedAccessException) when (overwrite && FileCopyWouldOverwrite(destPath, traits))
            {
                // Windows refuses to recreate (FileMode.Create) a hidden or
                // system file unless the caller asks for those attributes,
                // which a FileStream cannot. File.Copy asks for the source's,
                // so a hidden file copies over its own earlier copy; opening
                // the file and emptying it gives the same result here. The
                // attributes are settled at the end (see PreserveAttributes).
                var destination = new FileStream(destPath, FileMode.OpenOrCreate, FileAccess.Write,
                    FileShare.None, UnbufferedStream, FileOptions.Asynchronous);
                try
                {
                    destination.SetLength(0);
                }
                catch
                {
                    destination.Dispose();
                    throw;
                }
                return destination;
            }
        }

        // File.Copy's rule for an existing hidden or system destination: it is
        // overwritten only by a source that is hidden or system as well. A
        // read-only destination is refused either way.
        private static bool FileCopyWouldOverwrite(string destPath, CopyTraits traits)
        {
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows()) return false;
#else
            if (!IsWindows) return false;
#endif
            const FileAttributes guarded = FileAttributes.Hidden | FileAttributes.System;
            try
            {
                var existing = File.GetAttributes(destPath);
                return (existing & guarded) != 0
                    && (existing & guarded & ~traits.Attributes) == 0
                    && (existing & (FileAttributes.ReadOnly | FileAttributes.Directory)) == 0;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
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
