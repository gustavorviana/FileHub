using System;
using System.IO;
#if NET8_0_OR_GREATER
using System.Runtime.Versioning;
#endif
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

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
            => MoveCore(directory, name, progress, overwrite, options: null);

        public override FileEntry MoveTo(DirectoryEntry directory, string name, FileCopyOptions options)
            => MoveCore(directory, name, options?.Progress, options?.Overwrite ?? false, options);

        private FileEntry MoveCore(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite, FileCopyOptions options)
        {
            ThrowIfReadOnly();

            var metadata = MetadataFor(directory, options);
            if (directory is LocalDirectory localDir)
            {
                var (moved, target, leaf) = MoveWithinLocal(localDir, name, progress, overwrite, metadata, CancellationToken.None);
                if (moved != null)
                    return moved;
                directory = target;
                name = leaf;
            }

            return MoveAcrossDrivers(directory, name, progress, overwrite, metadata);
        }

        // What a copy into this directory carries: the call's own choice
        // first, then the choice of the hub this file belongs to, then none
        // (null: what the system's own copy carries). Only a Local
        // destination can hold any of it; for the others the answer is null.
        // A choice this system cannot honor is refused here, before any I/O.
        private CopyMetadata? MetadataFor(DirectoryEntry directory, FileCopyOptions options)
        {
            if (!(directory is LocalDirectory))
                return null;

            var requested = (options as LocalCopyOptions)?.Metadata ?? (Parent as LocalDirectory)?.DefaultCopyMetadata;
            if (requested.HasValue)
                CopyPlan.EnsureSupported(requested.Value, nameof(options));
            return requested;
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
        // A rename keeps all a file has, so the metadata chosen for the copy
        // only matters where the file has to be copied.
        private (FileEntry Moved, LocalDirectory Directory, string Leaf) MoveWithinLocal(
            LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite,
            CopyMetadata? metadata, CancellationToken cancellationToken)
        {
            if (NestedPath.HasSeparator(name))
            {
                if (NestedPath.TrySplitLeaf(name, out var subPath, out var leaf))
                    return MoveWithinLocal((LocalDirectory)localDir.CreateDirectory(subPath), leaf, progress, overwrite, metadata, cancellationToken);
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
                {
                    // Across volumes Windows' own move carries a fixed set.
                    // Asked for another, the move is a rename or nothing, and
                    // the library copies what was asked for.
                    var systemCarriesIt = metadata == null || metadata.Value == CopyPlan.WindowsNative;
                    if (!WindowsFileMove.Move(sourcePath, destPath, overwrite, acrossVolumes, copyAllowed: systemCarriesIt, progress, cancellationToken))
                        return (null, localDir, name);
                }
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
        private FileEntry MoveAcrossDrivers(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite, CopyMetadata? metadata)
        {
            var newFile = CopyCore(directory, name, progress, overwrite, metadata);
            DeleteSourceAfterCopy(newFile);
            return newFile;
        }

        private async Task<FileEntry> MoveAcrossDriversAsync(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite, CopyMetadata? metadata, CancellationToken cancellationToken)
        {
            var newFile = await CopyCoreAsync(directory, name, progress, overwrite, metadata, cancellationToken).ConfigureAwait(false);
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

        // Local→Local copies carry what File.Copy carries besides the bytes,
        // unless the call or the hub chose otherwise (see CopyMetadata): on
        // Windows through CopyFileEx (see WindowsFileCopy), elsewhere through
        // the stream pipeline shared with CopyToAsync (see CopyTraits). A
        // cross-driver destination falls back to the stream-based base copy.
        public override FileEntry CopyTo(DirectoryEntry directory, string name, IProgress<TransferStatus> progress = null, bool overwrite = false)
            => CopyCore(directory, name, progress, overwrite, MetadataFor(directory, options: null));

        public override FileEntry CopyTo(DirectoryEntry directory, string name, FileCopyOptions options)
            => CopyCore(directory, name, options?.Progress, options?.Overwrite ?? false, MetadataFor(directory, options));

        private FileEntry CopyCore(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite, CopyMetadata? metadata)
        {
            if (directory is LocalDirectory localDir)
                return CopyWithinLocal(localDir, name, progress, overwrite, metadata);

            return base.CopyTo(directory, name, progress, overwrite);
        }

        // Sync twin of CopyWithinLocalAsync — keep the two in step.
        private FileEntry CopyWithinLocal(LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite, CopyMetadata? metadata)
        {
            var (target, leaf, destPath) = ResolveLocalCopyTarget(localDir, name, overwrite);

            if (metadata.HasValue)
            {
                var chosen = CopyPlan.For(metadata.Value);
                // The streams of a file are carried by CopyFileEx only.
                if (IsWindows && chosen.ExtendedAttributes)
                    return CopyWithCopyFileEx(target, leaf, destPath, overwrite, progress, CancellationToken.None, chosen);
                return CopyWithStreams(target, leaf, destPath, overwrite, progress, chosen);
            }

            if (IsWindows)
                return CopyWithCopyFileEx(target, leaf, destPath, overwrite, progress, CancellationToken.None, plan: null);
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
            return CopyWithStreams(target, leaf, destPath, overwrite, progress, CopyPlan.SystemDefault(IsMacOS));
        }

        // Sync twin of CopyWithStreamsAsync — keep the two in step.
        private FileEntry CopyWithStreams(LocalDirectory target, string leaf, string destPath, bool overwrite,
            IProgress<TransferStatus> progress, CopyPlan plan)
        {
            CopyTraits traits;

            try
            {
                // Source first: a missing source must not leave an empty
                // destination behind.
                using (var source = GetReadStream())
                {
                    traits = ReadCopyTraits(source, destPath, plan);
                    var destination = OpenCopyDestination(destPath, overwrite, traits);
                    try
                    {
                        CarryBeforeContent(source, destination, destPath, traits, plan);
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

            CarryAfterContent(destPath, traits, plan);
            return new LocalFile(target, leaf);
        }

        // Windows: without a choice of metadata every Local→Local copy is one
        // CopyFileEx call, sync or async, with or without a progress sink. It
        // blocks the calling thread — CopyFileEx has no overlapped form — and
        // observes the token after every chunk. It carries the write time, the
        // attributes and the streams; a plan says what to add and take back.
#if NET8_0_OR_GREATER
        [SupportedOSPlatform("windows")]
#endif
        private FileEntry CopyWithCopyFileEx(LocalDirectory target, string leaf, string destPath, bool overwrite,
            IProgress<TransferStatus> progress, CancellationToken cancellationToken, CopyPlan? plan)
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

            if (plan.HasValue)
                FitCopyFileExToPlan(destPath, plan.Value);
            return new LocalFile(target, leaf);
        }

#if NET8_0_OR_GREATER
        [SupportedOSPlatform("windows")]
#endif
        private void FitCopyFileExToPlan(string destPath, CopyPlan plan)
        {
            try
            {
                if (plan.AccessControl)
                    WindowsFileSecurity.CopyAccessControl(Path, destPath);

                if (!plan.Permissions)
                {
                    var attributes = File.GetAttributes(destPath);
                    var without = attributes & ~CarriedAttributes;
                    if (without != attributes)
                        File.SetAttributes(destPath, without == 0 ? FileAttributes.Normal : without);
                }

                if (!plan.Timestamps)
                    SetLastWriteTimeOfCopy(destPath, DateTime.UtcNow);
            }
            catch (Exception ex) when (IsRefusal(ex))
            {
                DeleteFailedCopy(destPath);
                throw NotCarried(destPath, ex);
            }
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
            => MoveCoreAsync(directory, name, progress, overwrite, options: null, cancellationToken);

        public override Task<FileEntry> MoveToAsync(DirectoryEntry directory, string name, FileCopyOptions options, CancellationToken cancellationToken = default)
            => MoveCoreAsync(directory, name, options?.Progress, options?.Overwrite ?? false, options, cancellationToken);

        private Task<FileEntry> MoveCoreAsync(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite, FileCopyOptions options, CancellationToken cancellationToken)
        {
            ThrowIfReadOnly();
            return Task.Run(() =>
            {
                var metadata = MetadataFor(directory, options);
                if (directory is LocalDirectory localDir)
                {
                    // Already on a pool thread, so a move the system has to
                    // carry out as a copy blocks it inline.
                    var (moved, target, leaf) = MoveWithinLocal(localDir, name, progress, overwrite, metadata, cancellationToken);
                    if (moved != null)
                        return Task.FromResult(moved);
                    return MoveAcrossDriversAsync(target, leaf, progress, overwrite, metadata, cancellationToken);
                }

                return MoveAcrossDriversAsync(directory, name, progress, overwrite, metadata, cancellationToken);
            }, cancellationToken);
        }

        public override Task<FileEntry> CopyToAsync(DirectoryEntry directory, string name, IProgress<TransferStatus> progress = null, bool overwrite = false, CancellationToken cancellationToken = default)
            => Task.Run(() => CopyCoreAsync(directory, name, progress, overwrite, MetadataFor(directory, options: null), cancellationToken), cancellationToken);

        public override Task<FileEntry> CopyToAsync(DirectoryEntry directory, string name, FileCopyOptions options, CancellationToken cancellationToken = default)
            => Task.Run(() => CopyCoreAsync(directory, name, options?.Progress, options?.Overwrite ?? false, MetadataFor(directory, options), cancellationToken), cancellationToken);

        // Runs on a pool thread: the callers hop there first.
        private Task<FileEntry> CopyCoreAsync(DirectoryEntry directory, string name, IProgress<TransferStatus> progress, bool overwrite, CopyMetadata? metadata, CancellationToken cancellationToken)
        {
            if (directory is LocalDirectory localDir)
                return CopyWithinLocalAsync(localDir, name, progress, overwrite, metadata, cancellationToken);

            return base.CopyToAsync(directory, name, progress, overwrite, cancellationToken);
        }

        // Local→Local copy on the pool: one resolve, then a copy that can be
        // canceled between chunks and leaves no partial destination behind on
        // cancel or failure. On Windows that is CopyFileEx; elsewhere an
        // overlapped stream copy that carries the traits File.Copy does (see
        // CopyTraits). Unlike the generic base copy it never pre-creates the
        // destination and never deletes it to "make room".
        private Task<FileEntry> CopyWithinLocalAsync(LocalDirectory localDir, string name, IProgress<TransferStatus> progress, bool overwrite, CopyMetadata? metadata, CancellationToken cancellationToken)
        {
            var (target, leaf, destPath) = ResolveLocalCopyTarget(localDir, name, overwrite);

            if (metadata.HasValue)
            {
                var chosen = CopyPlan.For(metadata.Value);
                // The streams of a file are carried by CopyFileEx only.
                // Already on a pool thread, so the blocking call runs inline.
                if (IsWindows && chosen.ExtendedAttributes)
                    return Task.FromResult(CopyWithCopyFileEx(target, leaf, destPath, overwrite, progress, cancellationToken, chosen));
                return CopyWithStreamsAsync(target, leaf, destPath, overwrite, progress, chosen, cancellationToken);
            }

            if (IsWindows)
                return Task.FromResult(CopyWithCopyFileEx(target, leaf, destPath, overwrite, progress, cancellationToken, plan: null));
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
                return Task.FromResult(CopyWithFileCopy(target, leaf, destPath, overwrite));
            }
#endif
            return CopyWithStreamsAsync(target, leaf, destPath, overwrite, progress, CopyPlan.SystemDefault(IsMacOS), cancellationToken);
        }

        private async Task<FileEntry> CopyWithStreamsAsync(LocalDirectory target, string leaf, string destPath, bool overwrite,
            IProgress<TransferStatus> progress, CopyPlan plan, CancellationToken cancellationToken)
        {
            CopyTraits traits;

            try
            {
                // Source first: a missing source must not leave an empty
                // destination behind.
                using (var source = GetReadStream())
                {
                    traits = ReadCopyTraits(source, destPath, plan);
                    var destination = OpenCopyDestination(destPath, overwrite, traits);
                    try
                    {
                        CarryBeforeContent(source, destination, destPath, traits, plan);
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

            CarryAfterContent(destPath, traits, plan);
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

        // A copy that was asked for metadata it could not carry is not left
        // behind as if it were what was asked for.
        private FileHubException NotCarried(string destPath, Exception ex)
            => new FileHubException(
                $"Failed to copy \"{Path}\" to \"{destPath}\": the metadata asked for could not be carried, so no copy was left." +
                (ex == null ? string.Empty : " " + ex.Message), ex);

        private static bool IsRefusal(Exception ex)
            => (ex is IOException || ex is UnauthorizedAccessException) && !(ex is FileHubException);

        // Windows will not delete a read-only file, and a copy may have
        // received that attribute before the step that failed.
        private static void DeleteFailedCopy(string destPath)
        {
            try
            {
                if (IsWindows)
                {
                    var attributes = File.GetAttributes(destPath);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(destPath, attributes & ~FileAttributes.ReadOnly);
                }

                File.Delete(destPath);
            }
            catch
            {
                /* best effort cleanup */
            }
        }

        // .NET Framework opens the file for writing to set a time, which a
        // read-only file refuses.
        private static void SetLastWriteTimeOfCopy(string destPath, DateTime lastWriteUtc)
        {
            var attributes = File.GetAttributes(destPath);
            var readOnly = (attributes & FileAttributes.ReadOnly) != 0;
            if (readOnly)
                File.SetAttributes(destPath, attributes & ~FileAttributes.ReadOnly);
            try
            {
                File.SetLastWriteTimeUtc(destPath, lastWriteUtc);
            }
            finally
            {
                if (readOnly)
                    File.SetAttributes(destPath, attributes);
            }
        }

        // What the stream pipeline reads from the source to carry besides the
        // bytes. Without a choice of metadata that is what File.Copy carries
        // on Unix: the last write time and the permission bits (and, on macOS,
        // the extended attributes and the access control list). Without the
        // bits a copy silently becomes more visible than its source — a 0600
        // file readable by every user.
        private sealed class CopyTraits
        {
            public DateTime LastWriteUtc;

            // Windows: read-only, hidden, system.
            public FileAttributes Attributes;

#if NET8_0_OR_GREATER
            // Outside Windows: the most the copy may have. See ReadCopyTraits.
            public UnixFileMode PermissionBits;

            // Linux, when the plan carries the access control list and the
            // source has one.
            public byte[] AccessAcl;
#endif
        }

        private const FileAttributes CarriedAttributes =
            FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;

#if NET8_0_OR_GREATER
        // rwx for user, group and other — not setuid, setgid or the sticky bit,
        // which File.Copy does not carry either.
        private const UnixFileMode CarriedPermissionBits =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        [SupportedOSPlatformGuard("windows")]
        private static bool IsWindows => OperatingSystem.IsWindows();

        private static bool IsMacOS => OperatingSystem.IsMacOS();
#else
        private static readonly bool IsWindows = System.IO.Path.DirectorySeparatorChar == '\\';

        // This build cannot tell, and has nothing macOS-specific to do.
        private const bool IsMacOS = false;
#endif

        private CopyTraits ReadCopyTraits(Stream source, string destPath, CopyPlan plan)
        {
            var traits = new CopyTraits { LastWriteUtc = File.GetLastWriteTimeUtc(Path) };
            if (IsWindows)
            {
                traits.Attributes = File.GetAttributes(Path) & CarriedAttributes;
                return traits;
            }

#if NET8_0_OR_GREATER
            traits.PermissionBits = File.GetUnixFileMode(Path) & CarriedPermissionBits;

            var handle = (source as FileStream)?.SafeFileHandle;
            if (handle == null)
            {
                // Not the stream this class opens: nothing to read the
                // system's metadata from.
                if (plan.Strict && (plan.ExtendedAttributes || plan.AccessControl))
                    throw NotCarried(destPath, null);
                return traits;
            }

            if (OperatingSystem.IsLinux())
                ReadAccessAcl(handle, destPath, traits, plan);
#endif
            return traits;
        }

#if NET8_0_OR_GREATER
        // With an access control list, the group bits of the mode are not the
        // owning group's permission but the list's mask. A copy that takes the
        // bits and leaves the list behind would hand the mask to the owning
        // group: unless the list goes along, the bits are cut down first.
        [SupportedOSPlatform("linux")]
        private void ReadAccessAcl(SafeFileHandle source, string destPath, CopyTraits traits, CopyPlan plan)
        {
            byte[] acl;
            try
            {
                acl = LinuxFileMetadata.ReadAccessAcl(source);
            }
            catch (IOException ex) when (!(ex is FileHubException))
            {
                if (plan.Strict)
                    throw NotCarried(destPath, ex);
                // A file system that cannot say has, most likely, no list.
                return;
            }

            if (acl == null)
                return;

            if (plan.AccessControl)
                traits.AccessAcl = acl;
            else
                traits.PermissionBits = LinuxFileMetadata.WithoutAccessAcl(traits.PermissionBits, acl);
        }
#endif

        // Runs before the first byte is written, so the content never sits in
        // a file more open than its source. On Windows nothing goes in before
        // the content: a read-only file could not be written to.
        private void CarryBeforeContent(Stream source, Stream destination, string destPath, CopyTraits traits, CopyPlan plan)
        {
            if (IsWindows)
                return;

#if NET8_0_OR_GREATER
            var to = ((FileStream)destination).SafeFileHandle;
            var from = (source as FileStream)?.SafeFileHandle;

            ApplyPermissionBits(to, destPath, traits, plan);
            if (from == null)
                return;

            if (OperatingSystem.IsLinux())
                CarryLinuxMetadata(from, to, destPath, traits, plan);
            else if (OperatingSystem.IsMacOS())
                CarryMacMetadata(from, to, destPath, plan);
#endif
        }

#if NET8_0_OR_GREATER
        // A new destination is already created with the source's bits (see
        // OpenCopyDestination), but the umask filters that request and an
        // overwritten file keeps the mode it had.
        [UnsupportedOSPlatform("windows")]
        private void ApplyPermissionBits(SafeFileHandle destination, string destPath, CopyTraits traits, CopyPlan plan)
        {
            try
            {
                // The access control list is defined over the bits, so it
                // carries them.
                if (plan.Permissions || plan.AccessControl)
                {
                    File.SetUnixFileMode(destination, traits.PermissionBits);
                    return;
                }

                // Not carried: the copy keeps the bits it has — a new file,
                // the ones the system gave — minus any the source lacks.
                var current = File.GetUnixFileMode(destination);
                var narrowed = current & traits.PermissionBits;
                if (narrowed != current)
                    File.SetUnixFileMode(destination, narrowed);
            }
            catch (UnauthorizedAccessException ex)
            {
                // An existing destination owned by someone else: its mode is
                // not ours to change. File.Copy keeps going here as well.
                if (plan.Strict && (plan.Permissions || plan.AccessControl))
                    throw NotCarried(destPath, ex);
            }
        }

        [SupportedOSPlatform("linux")]
        private void CarryLinuxMetadata(SafeFileHandle source, SafeFileHandle destination, string destPath, CopyTraits traits, CopyPlan plan)
        {
            try
            {
                if (plan.AccessControl)
                {
                    if (traits.AccessAcl != null)
                        LinuxFileMetadata.WriteAccessAcl(destination, traits.AccessAcl);
                    else
                        LinuxFileMetadata.RemoveAccessAcl(destination);
                }

                if (plan.ExtendedAttributes)
                    LinuxFileMetadata.CopyUserAttributes(source, destination);
            }
            catch (IOException ex) when (!(ex is FileHubException))
            {
                throw NotCarried(destPath, ex);
            }
        }

        // Best effort without a choice of metadata, as the write time: a
        // volume that cannot hold it still gets the content.
        [SupportedOSPlatform("macos")]
        private void CarryMacMetadata(SafeFileHandle source, SafeFileHandle destination, string destPath, CopyPlan plan)
        {
            var carried = MacFileMetadata.TryCopy(source, destination, plan.ExtendedAttributes, plan.AccessControl);
            if (!carried && plan.Strict)
                throw NotCarried(destPath, null);
        }
#endif

        // What can only be set once the content is in place and the file is
        // closed: the write time and, on Windows, the access control entries
        // and the attributes (read-only last).
        private void CarryAfterContent(string destPath, CopyTraits traits, CopyPlan plan)
        {
            if (!plan.Strict)
            {
                if (plan.Timestamps)
                    PreserveLastWriteTime(destPath, traits.LastWriteUtc);
                return;
            }

            try
            {
                if (plan.Timestamps)
                    File.SetLastWriteTimeUtc(destPath, traits.LastWriteUtc);

                if (IsWindows)
                {
                    if (plan.AccessControl)
                        WindowsFileSecurity.CopyAccessControl(Path, destPath);
                    if (plan.Permissions && traits.Attributes != 0)
                        File.SetAttributes(destPath, File.GetAttributes(destPath) | traits.Attributes);
                }
            }
            catch (Exception ex) when (IsRefusal(ex))
            {
                DeleteFailedCopy(destPath);
                throw NotCarried(destPath, ex);
            }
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
                if (!IsWindows)
                    options.UnixCreateMode = traits.PermissionBits;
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
