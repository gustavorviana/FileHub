using System;
using System.IO;
using System.Runtime.InteropServices;
#if NET8_0_OR_GREATER
using System.Runtime.Versioning;
#endif
using System.Threading;

namespace FileHub.Local
{
    /// <summary>
    /// Moves a file with <c>MoveFileWithProgress</c>. Inside one volume that is
    /// a rename: no byte is copied and, when overwriting, the destination is
    /// replaced in one step. Across volumes Windows copies and
    /// then deletes, with the progress routine of <c>CopyFileEx</c>: it carries
    /// all a file has, reports progress, can be canceled between chunks, and
    /// refuses to start when the source could not be deleted afterwards, so a
    /// move never ends with the file in both places.
    /// </summary>
#if NET8_0_OR_GREATER
    [SupportedOSPlatform("windows")]
#endif
    internal static class WindowsFileMove
    {
        private const uint MoveFileReplaceExisting = 0x00000001;
        private const uint MoveFileCopyAllowed = 0x00000002;
        private const uint MoveFileWriteThrough = 0x00000008;

        private const int ErrorNotSameDevice = 17;

        /// <summary>
        /// Blocks until the move ends. A canceled or failed move leaves the
        /// source where it was and no partial destination. Failures surface as
        /// the exceptions <c>File.Move</c> throws for them.
        /// <para>
        /// <paramref name="acrossVolumes"/> is a hint: it asks Windows to flush
        /// the copy to disk before the source is deleted. A rename reports no
        /// progress, so the sink gets one report for the whole file then.
        /// </para>
        /// </summary>
        public static void Move(string sourcePath, string destinationPath, bool overwrite, bool acrossVolumes,
            IProgress<TransferStatus> progress, CancellationToken cancellationToken)
            => Move(sourcePath, destinationPath, overwrite, acrossVolumes, copyAllowed: true, progress, cancellationToken);

        /// <summary>
        /// Without <paramref name="copyAllowed"/> the move is a rename or
        /// nothing: when the two paths are on different volumes it changes
        /// nothing and returns <c>false</c>, and the caller copies the file
        /// its own way.
        /// </summary>
        public static bool Move(string sourcePath, string destinationPath, bool overwrite, bool acrossVolumes, bool copyAllowed,
            IProgress<TransferStatus> progress, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var source = Path.GetFullPath(sourcePath);
            var destination = Path.GetFullPath(destinationPath);
            var observer = new WindowsFileCopy.Observer(progress, cancellationToken);

            var flags = copyAllowed ? MoveFileCopyAllowed : 0u;
            if (overwrite) flags |= MoveFileReplaceExisting;
            if (acrossVolumes && copyAllowed) flags |= MoveFileWriteThrough;

            var moved = MoveFileWithProgress(WindowsFileCopy.Extended(source), WindowsFileCopy.Extended(destination),
                observer.Routine, IntPtr.Zero, flags);
            var error = moved ? 0 : Marshal.GetLastWin32Error();

            if (!moved)
            {
                if (!copyAllowed && error == ErrorNotSameDevice)
                    return false;
                observer.ThrowIfStopped(error);
                throw WindowsFileCopy.ExceptionFor(error, source, destination);
            }

            if (progress != null && !observer.Reported)
            {
                var length = new FileInfo(destination).Length;
                progress.Report(new TransferStatus(length, length));
            }

            return true;
        }

        [DllImport("kernel32.dll", EntryPoint = "MoveFileWithProgressW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileWithProgress(
            string existingFileName, string newFileName, WindowsFileCopy.ProgressRoutine progressRoutine,
            IntPtr data, uint flags);
    }
}
