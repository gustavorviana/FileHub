using System;
using System.Threading;
using System.Threading.Tasks;

namespace FileHub
{
    /// <summary>
    /// The walk of a directory copy that goes file by file, shared by the
    /// drivers: measuring the tree for the progress total, and copying its
    /// contents into a directory that already exists.
    /// </summary>
    internal static class DirectoryTreeCopy
    {
        /// <summary>Bytes of every file under <paramref name="source"/>.</summary>
        public static long Measure(DirectoryEntry source)
        {
            long total = 0;
            foreach (var file in source.GetFiles())
                total += Math.Max(file.Length, 0);
            foreach (var subDir in source.GetDirectories())
                total += Measure(subDir);
            return total;
        }

        /// <inheritdoc cref="Measure(DirectoryEntry)"/>
        public static async Task<long> MeasureAsync(DirectoryEntry source, CancellationToken cancellationToken)
        {
            long total = 0;
#if NET8_0_OR_GREATER
            await foreach (var file in source.GetFilesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                total += Math.Max(file.Length, 0);
            await foreach (var subDir in source.GetDirectoriesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                total += await MeasureAsync(subDir, cancellationToken).ConfigureAwait(false);
#else
            foreach (var file in await source.GetFilesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                total += Math.Max(file.Length, 0);
            foreach (var subDir in await source.GetDirectoriesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                total += await MeasureAsync(subDir, cancellationToken).ConfigureAwait(false);
#endif
            return total;
        }

        /// <summary>
        /// Copies the files and subdirectories of <paramref name="source"/>
        /// into <paramref name="destination"/>. Each file is copied with
        /// <paramref name="fileOptions"/>; when the copy reports progress,
        /// <paramref name="progress"/> is the sink in those options too.
        /// </summary>
        public static void CopyContents(DirectoryEntry source, DirectoryEntry destination, FileCopyOptions fileOptions, DirectoryCopyProgress progress)
        {
            foreach (var file in source.GetFiles())
            {
                file.CopyTo(destination, file.Name, fileOptions);
                progress?.FileDone(file);
            }

            foreach (var subDir in source.GetDirectories())
            {
                var newSubDir = destination.CreateDirectory(subDir.Name);
                CopyContents(subDir, newSubDir, fileOptions, progress);
            }
        }

        /// <inheritdoc cref="CopyContents(DirectoryEntry, DirectoryEntry, FileCopyOptions, DirectoryCopyProgress)"/>
        public static async Task CopyContentsAsync(DirectoryEntry source, DirectoryEntry destination, FileCopyOptions fileOptions, DirectoryCopyProgress progress, CancellationToken cancellationToken)
        {
#if NET8_0_OR_GREATER
            await foreach (var file in source.GetFilesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                await file.CopyToAsync(destination, file.Name, fileOptions, cancellationToken).ConfigureAwait(false);
                progress?.FileDone(file);
            }

            await foreach (var subDir in source.GetDirectoriesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                var newSubDir = await destination.CreateDirectoryAsync(subDir.Name, cancellationToken).ConfigureAwait(false);
                await CopyContentsAsync(subDir, newSubDir, fileOptions, progress, cancellationToken).ConfigureAwait(false);
            }
#else
            foreach (var file in await source.GetFilesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                await file.CopyToAsync(destination, file.Name, fileOptions, cancellationToken).ConfigureAwait(false);
                progress?.FileDone(file);
            }

            foreach (var subDir in await source.GetDirectoriesAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                var newSubDir = await destination.CreateDirectoryAsync(subDir.Name, cancellationToken).ConfigureAwait(false);
                await CopyContentsAsync(subDir, newSubDir, fileOptions, progress, cancellationToken).ConfigureAwait(false);
            }
#endif
        }
    }
}
