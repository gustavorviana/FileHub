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

            var observer = new Observer(progress, cancellationToken);

            // The routine needs no GC.KeepAlive: the runtime keeps a delegate
            // passed to a P/Invoke alive until the call returns, and CopyFileEx
            // never calls it after that.
            var cancel = 0;
            var copied = CopyFileEx(Extended(source), Extended(destination), observer.Routine, IntPtr.Zero, ref cancel,
                overwrite ? 0u : CopyFileFailIfExists);
            var error = copied ? 0 : Marshal.GetLastWin32Error();

            if (copied)
                return;

            observer.ThrowIfStopped(error);
            throw ExceptionFor(error, source, destination);
        }

        /// <summary>
        /// The progress routine <c>CopyFileEx</c> and <c>MoveFileWithProgress</c>
        /// share: reports the file's content after each chunk and stops the
        /// operation when the token is canceled or the sink throws.
        /// </summary>
        internal sealed class Observer
        {
            private readonly IProgress<TransferStatus> _progress;
            private readonly CancellationToken _cancellationToken;
            private ExceptionDispatchInfo _sinkFailure;

            public Observer(IProgress<TransferStatus> progress, CancellationToken cancellationToken)
            {
                _progress = progress;
                _cancellationToken = cancellationToken;
                if (progress != null || cancellationToken.CanBeCanceled)
                    Routine = OnProgress;
            }

            /// <summary>Null when there is nothing to report to and nothing that can cancel.</summary>
            public ProgressRoutine Routine { get; }

            /// <summary>Whether the sink received at least one report.</summary>
            public bool Reported { get; private set; }

            /// <summary>
            /// After a failed call: rethrows what the sink threw, or the cancel
            /// the routine answered with. Returns when the failure was neither.
            /// </summary>
            public void ThrowIfStopped(int error)
            {
                _sinkFailure?.Throw();
                if (error == ErrorRequestAborted)
                    _cancellationToken.ThrowIfCancellationRequested();
            }

            private uint OnProgress(long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
                uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data)
            {
                try
                {
                    if (_progress != null && callbackReason == CallbackChunkFinished && streamNumber == ContentStream)
                    {
                        _progress.Report(new TransferStatus(streamBytesTransferred, streamSize));
                        Reported = true;
                    }
                }
                catch (Exception ex)
                {
                    // An exception must not unwind through the system call:
                    // stop the operation and rethrow once it has returned.
                    _sinkFailure = ExceptionDispatchInfo.Capture(ex);
                    return ProgressCancel;
                }

                return _cancellationToken.IsCancellationRequested ? ProgressCancel : ProgressContinue;
            }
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
        internal static Exception ExceptionFor(int error, string source, string destination)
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
        internal delegate uint ProgressRoutine(
            long totalFileSize, long totalBytesTransferred, long streamSize, long streamBytesTransferred,
            uint streamNumber, uint callbackReason, IntPtr sourceFile, IntPtr destinationFile, IntPtr data);

        [DllImport("kernel32.dll", EntryPoint = "CopyFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CopyFileEx(
            string existingFileName, string newFileName, ProgressRoutine progressRoutine,
            IntPtr data, ref int cancel, uint copyFlags);
    }
}
