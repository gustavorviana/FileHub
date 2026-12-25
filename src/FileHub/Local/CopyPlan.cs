using System;

namespace FileHub.Local
{
    /// <summary>
    /// What one Local copy carries besides the content, and how it treats what
    /// it cannot carry: a plan made from a <see cref="CopyMetadata"/> value is
    /// strict, the system's default is best effort.
    /// </summary>
    internal readonly struct CopyPlan
    {
        private readonly CopyMetadata _carried;

        private CopyPlan(CopyMetadata carried, bool strict)
        {
            _carried = carried;
            Strict = strict;
        }

        /// <summary>Whether metadata that cannot be carried fails the copy.</summary>
        public bool Strict { get; }

        public bool Timestamps => (_carried & CopyMetadata.Timestamps) != 0;
        public bool Permissions => (_carried & CopyMetadata.Permissions) != 0;
        public bool ExtendedAttributes => (_carried & CopyMetadata.ExtendedAttributes) != 0;
        public bool AccessControl => (_carried & CopyMetadata.AccessControl) != 0;

        /// <summary>The caller named what to carry.</summary>
        public static CopyPlan For(CopyMetadata requested) => new CopyPlan(requested, strict: true);

        /// <summary>
        /// What the stream pipeline carries when nobody chose, outside
        /// Windows: what <c>File.Copy</c> carries there. On macOS that is all
        /// a file has; elsewhere the write time and the permission bits.
        /// </summary>
        public static CopyPlan SystemDefault(bool isMacOS)
            => new CopyPlan(isMacOS ? CopyMetadata.All : CopyMetadata.Timestamps | CopyMetadata.Permissions, strict: false);

        /// <summary>
        /// What <c>CopyFileEx</c> and a move across volumes carry on Windows
        /// by themselves. A request for exactly this needs no further step.
        /// </summary>
        public const CopyMetadata WindowsNative =
            CopyMetadata.Timestamps | CopyMetadata.Permissions | CopyMetadata.ExtendedAttributes;

        /// <summary>
        /// Refuses, before any I/O, a value this system or this build cannot
        /// honor. A value is a guarantee, so it is not quietly narrowed.
        /// </summary>
        public static void EnsureSupported(CopyMetadata requested, string parameterName)
        {
            if ((requested & ~CopyMetadata.All) != 0)
                throw new ArgumentOutOfRangeException(parameterName, requested, "Unknown CopyMetadata value.");

            if (System.IO.Path.DirectorySeparatorChar == '\\')
                return;

#if NET8_0_OR_GREATER
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                return;

            const CopyMetadata needsSystemSupport = CopyMetadata.ExtendedAttributes | CopyMetadata.AccessControl;
            if ((requested & needsSystemSupport) != 0)
                throw new NotSupportedException(
                    "Copying extended attributes or access control lists is supported on Windows, Linux and macOS only. " +
                    "Leave CopyMetadata unset to carry what the system's own copy carries.");
#else
            throw new NotSupportedException(
                "Outside Windows, choosing what a copy carries needs the net8.0 build of FileHub (.NET 8 or later): " +
                "this build cannot read or set Unix permission bits. " +
                "Leave CopyMetadata unset to carry what the system's own copy carries.");
#endif
        }
    }
}
