using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
#if NET8_0_OR_GREATER
using System.Runtime.Versioning;
#endif
using System.Text;

namespace FileHub.Local
{
    /// <summary>
    /// Moves a file inside one file system with the system's own calls, and
    /// says so when the two paths are on different file systems instead of
    /// copying behind the caller's back, as <c>File.Move</c> does. The caller
    /// then copies with its own pipeline: with progress, cancel and a clear
    /// report when the source cannot be removed afterwards.
    /// </summary>
#if NET8_0_OR_GREATER
    [UnsupportedOSPlatform("windows")]
#endif
    internal static class UnixFileMove
    {
        internal enum Outcome
        {
            Moved,
            CrossDevice,
        }

        // The same numbers on Linux, macOS and the BSDs.
        private const int NoEntry = 2;       // ENOENT
        private const int Exists = 17;       // EEXIST
        private const int CrossDevice = 18;  // EXDEV
        private const int NoAccess = 13;     // EACCES
        private const int NotPermitted = 1;  // EPERM

        /// <summary>
        /// With <paramref name="overwrite"/> the destination is replaced in one
        /// step (<c>rename</c>). Without it the move never replaces a file,
        /// not even one that appeared after the caller looked: the destination
        /// is created as a second name for the file (<c>link</c>), which fails
        /// if the name is taken, and the first name is removed after.
        /// </summary>
        public static Outcome Move(string sourcePath, string destinationPath, bool overwrite)
        {
            var source = Encode(sourcePath);
            var destination = Encode(destinationPath);

            if (overwrite)
            {
                if (rename(source, destination) == 0)
                    return Outcome.Moved;

                var renameError = Marshal.GetLastWin32Error();
                if (renameError == CrossDevice)
                    return Outcome.CrossDevice;
                throw ExceptionFor(renameError, sourcePath, destinationPath);
            }

            if (link(source, destination) == 0)
            {
                if (unlink(source) == 0)
                    return Outcome.Moved;

                // The file is whole under its first name: take the second back.
                var unlinkError = Marshal.GetLastWin32Error();
                unlink(destination);
                throw ExceptionFor(unlinkError, sourcePath, destinationPath);
            }

            var linkError = Marshal.GetLastWin32Error();
            switch (linkError)
            {
                case CrossDevice:
                    return Outcome.CrossDevice;
                case Exists:
                case NoEntry:
                    throw ExceptionFor(linkError, sourcePath, destinationPath);
                default:
                    // A file system without hard links (FAT), or a link the
                    // system will not allow. Both paths are on one file
                    // system — the cross-device answer comes first — so the
                    // runtime's move is a rename here.
                    File.Move(sourcePath, destinationPath);
                    return Outcome.Moved;
            }
        }

        private static byte[] Encode(string path) => Encoding.UTF8.GetBytes(path + "\0");

        private static Exception ExceptionFor(int error, string source, string destination)
        {
            var path = error != Exists && !File.Exists(source) ? source : destination;
            var message = $"{new Win32Exception(error).Message} (\"{path}\")";
            switch (error)
            {
                case NoEntry:
                    return ReferenceEquals(path, source)
                        ? new FileNotFoundException(message, path)
                        : (Exception)new DirectoryNotFoundException(message);
                case NoAccess:
                case NotPermitted:
                    return new UnauthorizedAccessException(message);
                default:
                    return new IOException(message);
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int rename(byte[] oldPath, byte[] newPath);

        [DllImport("libc", SetLastError = true)]
        private static extern int link(byte[] oldPath, byte[] newPath);

        [DllImport("libc", SetLastError = true)]
        private static extern int unlink(byte[] path);
    }
}
