using System;
using System.IO;

namespace FileHub.Local
{
    /// <summary>
    /// File hub backed by the local file system, sandboxed to a root directory.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Threading.</b> Sync members run entirely on the calling thread. The
    /// <c>*Async</c> members never do: the OS has no asynchronous API for
    /// metadata operations (existence checks, opening, listing, rename, delete),
    /// so they run those calls on the thread pool, and file content moves through
    /// <see cref="System.IO.FileOptions.Asynchronous"/> streams. Awaiting them from
    /// a UI thread keeps it responsive even on a slow removable volume. On Unix
    /// the runtime services asynchronous file I/O from the thread pool, which
    /// still keeps the caller free.
    /// </para>
    /// <para>
    /// <b>Cancellation.</b> The token is checked before any work starts (a
    /// canceled token yields a canceled task and no I/O) and between entries or
    /// 1 MiB chunks in long operations — listings, recursive copies, stream
    /// transfers. A system call already in progress is never abandoned, so a
    /// canceled mutation can't complete after the caller was told it was
    /// canceled; to stop waiting on a read-only query against a hung device, use
    /// <c>WaitAsync(cancellationToken)</c> on the returned task. Once the copy step
    /// of a move has finished, the source delete runs regardless of the token.
    /// </para>
    /// <para>
    /// <b>Progress.</b> <see cref="System.IProgress{T}"/> callbacks of async copies
    /// and moves run on thread-pool threads; use <see cref="System.Progress{T}"/>
    /// to marshal them to a UI thread.
    /// </para>
    /// <para>
    /// Entries are not thread-safe: don't use one entry from concurrent calls.
    /// Each pending async call occupies a pool thread while its system call
    /// blocks, so bound the fan-out against a device that may hang.
    /// </para>
    /// </remarks>
    public class LocalFileHub : ILocalFileHub
    {
        public DirectoryEntry Root { get; }

        public LocalFileHub(string rootPath) : this(rootPath, options: null)
        {
        }

        /// <summary>
        /// Opens a hub on <paramref name="rootPath"/> with the options given.
        /// <c>null</c> options are the defaults. The options are read here,
        /// once: changing the object afterwards does not change the hub.
        /// </summary>
        /// <exception cref="NotSupportedException">
        /// <see cref="LocalHubOptions.CopyMetadata"/> names something this
        /// system cannot carry (see <see cref="CopyMetadata"/>).
        /// </exception>
        public LocalFileHub(string rootPath, LocalHubOptions options)
        {
            var copyMetadata = options?.CopyMetadata;
            if (copyMetadata.HasValue)
                CopyPlan.EnsureSupported(copyMetadata.Value, nameof(options));

            var resolved = ResolvePath(rootPath);
            Root = new LocalDirectory(resolved, rootPath: resolved, parent: null, copyMetadata: copyMetadata);
        }

        private static string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("Root path cannot be null or empty.", nameof(path));

            if (path.StartsWith("~"))
                path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path.Substring(1).TrimStart('/', '\\'));

            return Path.GetFullPath(path);
        }
    }
}
