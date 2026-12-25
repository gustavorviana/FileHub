#if NET8_0_OR_GREATER
using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace FileHub.Local
{
    /// <summary>
    /// Carries from one open file to another what macOS keeps beside the
    /// content and the permission bits: the extended attributes (the
    /// quarantine mark of a downloaded file, Finder tags, the resource fork)
    /// and the access control list. <c>File.Copy</c> carries them through the
    /// same system routine; a stream copy does not.
    /// </summary>
    [SupportedOSPlatform("macos")]
    internal static class MacFileMetadata
    {
        // copyfile.h
        private const uint CopyFileAcl = 1 << 0;
        private const uint CopyFileXattr = 1 << 2;

        /// <summary>
        /// Returns <c>false</c> when the system could not carry everything,
        /// for instance to a volume that holds no extended attributes. The
        /// content of the destination is never touched.
        /// </summary>
        public static bool TryCopy(SafeFileHandle source, SafeFileHandle destination,
            bool extendedAttributes = true, bool accessControl = true)
        {
            var flags = (extendedAttributes ? CopyFileXattr : 0) | (accessControl ? CopyFileAcl : 0);
            if (flags == 0)
                return true;

            bool sourceHeld = false, destinationHeld = false;
            try
            {
                source.DangerousAddRef(ref sourceHeld);
                destination.DangerousAddRef(ref destinationHeld);
                return fcopyfile(
                    source.DangerousGetHandle().ToInt32(), destination.DangerousGetHandle().ToInt32(),
                    IntPtr.Zero, flags) == 0;
            }
            finally
            {
                if (destinationHeld) destination.DangerousRelease();
                if (sourceHeld) source.DangerousRelease();
            }
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int fcopyfile(int from, int to, IntPtr state, uint flags);
    }
}
#endif
