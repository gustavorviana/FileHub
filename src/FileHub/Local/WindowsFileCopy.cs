using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
#if NET8_0_OR_GREATER
using System.Runtime.Versioning;
#endif
using System.Threading;

namespace FileHub.Local
{
    /// <summary>
    /// Copies a file with <c>CopyFileEx</c>, the Windows call behind
    /// <c>File.Copy</c>. Unlike a stream copy it carries everything Windows
    /// keeps for a file — attributes, timestamps, alternate data streams — and
    /// unlike <c>File.Copy</c> it reports progress and can be canceled between
    /// chunks, through the progress routine <c>File.Copy</c> leaves out.
    /// </summary>
#if NET8_0_OR_GREATER
    [SupportedOSPlatform("windows")]
#endif
    internal static class WindowsFileCopy
    {
        private const int MaxPath = 260;

        private const uint CopyFileFailIfExists = 0x00000001;

        private const uint ProgressContinue = 0;
        private const uint ProgressCancel = 1;

        private const uint CallbackChunkFinished = 0;

        // The unnamed stream, the file's content, is the first one copied.
        private const uint ContentStream = 1;

        private const int ErrorFileNotFound = 2;
        private const int ErrorPathNotFound = 3;
        private const int ErrorAccessDenied = 5;
        private const int ErrorFileExists = 80;
        private const int ErrorFilenameExceedsRange = 206;
        private const int ErrorRequestAborted = 1235;

        /// <summary>
        /// Blocks until the copy ends. A canceled or failed copy leaves no
        /// destination behind: <c>CopyFileEx</c> deletes it. Failures surface
        /// as the exceptions <c>File.Copy</c> throws for them.
        /// <para>
        /// The progress sink receives the bytes of the file's content after
        /// each chunk. The alternate data streams are copied but not counted,
        /// so the total reported is the file's length.
        /// </para>
        /// </summary>
        public static void Copy(string sourcePath, string destinationPath, bool overwrite,
            IProgress<TransferStatus> progress, CancellationToken cancellationToken)
        {
            // A token canceled before the copy starts must not cost an
            // existing destination its content: CopyFileEx would open it,
            // see the cancel on its first callback and delete it.
            cancellationToken.ThrowIfCancellationRequested();

            var source = Path.GetFullPath(sourcePath);
            var destination = Path.GetFullPath(destinationPath);

            ExceptionDispatchInfo sinkFailure = null;
            CopyProgressRoutine routine = null;
            if (progress != null || cancellationToken.CanBeCanceled)
            {
                routine = (totalFileSize, totalBytesTransferred, streamSize, streamBytesTransferred,
                    streamNumber, callbackReason, sourceFile, destinationFile, data) =>
                {
                    try
                    {
                        if (progress != null && callbackReason == CallbackChunkFinished && streamNumber == ContentStream)
                            progress.Report(new TransferStatus(streamBytesTransferred, streamSize));
                    }
                    catch (Exception ex)
                    {
                        // An exception must not unwind through CopyFileEx:
                        // stop the copy and rethrow once it has returned.
                        sinkFailure = ExceptionDispatchInfo.Capture(ex);
                        return ProgressCancel;
                    }

                    return cancellationToken.IsCancellationRequested ? ProgressCancel : ProgressContinue;
                };
            }

            // The routine needs no GC.KeepAlive: the runtime keeps a delegate
            // passed to a P/Invoke alive until the call returns, and CopyFileEx
            // never calls it after that.
            var cancel = 0;
            var copied = CopyFileEx(Extended(source), Extended(destination), routine, IntPtr.Zero, ref cancel,
                overwrite ? 0u : CopyFileFailIfExists);
            var error = copied ? 0 : Marshal.GetLastWin32Error();

            if (copied)
                return;

            sinkFailure?.Throw();
            if (error == ErrorRequestAborted)
                cancellationToken.ThrowIfCancellationRequested();
            throw ExceptionFor(error, source, destination);
        }

        // Win32 takes a plain path up to MAX_PATH. File.Copy passes a longer
        // one in the extended form, and so does this.
        internal static string Extended(string fullPath)
        {
            if (fullPath.Length < MaxPath
                || fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
                || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
                return fullPath;

            return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + fullPath.Substring(2)
                : @"\\?\" + fullPath;
        }

        // The same exception types File.Copy maps these errors to. CopyFileEx
        // does not say which of the two paths an error is about: as File.Copy
        // does, blame the destination unless the source is the one missing.
        private static Exception ExceptionFor(int error, string source, string destination)
        {
            if (error == ErrorAccessDenied && Directory.Exists(destination))
                return new IOException($"The target \"{destination}\" is a directory, not a file.", HResultFor(error));

            var path = error != ErrorFileExists && !File.Exists(source) ? source : destination;
            var message = $"{new Win32Exception(error).Message} (\"{path}\")";
            switch (error)
            {
                case ErrorFileNotFound:
                    return new FileNotFoundException(message, path);
                case ErrorPathNotFound:
                    return new DirectoryNotFoundException(message);
                case ErrorAccessDenied:
                    return new UnauthorizedAccessException(message);
                case ErrorFilenameExceedsRange:
                    return new PathTooLongException(message);
                default:
                    return new IOException(message, HResultFor(error));
            }
        }

        private static int HResultFor(int error) => unchecked((int)(0x80070000u | (uint)error));

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint CopyProgressRoutine(
            long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
            uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

        [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CopyFileEx(
            string existingFileName, string newFileName, CopyProgressRoutine progressRoutine,
            IntPtr data, ref int cancel, uint copyFlags);
    }
}
