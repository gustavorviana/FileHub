using System;

namespace FileHub
{
    /// <summary>
    /// Options of a directory copy
    /// (<see cref="DirectoryEntry.CopyTo(DirectoryEntry, string, DirectoryCopyOptions)"/>
    /// and its asynchronous form).
    /// <para>
    /// Every driver honors <see cref="Overwrite"/> and <see cref="Progress"/>.
    /// A driver can add its own options in a subclass, passed through the same
    /// parameter: the driver of the directory being copied reads the ones it
    /// knows, and the others never see them. See
    /// <see cref="Local.LocalDirectoryCopyOptions"/>.
    /// </para>
    /// </summary>
    public class DirectoryCopyOptions
    {
        /// <summary>
        /// Whether the copy may go into a directory that already exists.
        /// <c>false</c> (the default) makes the copy fail with
        /// <see cref="FileAlreadyExistsException"/> before anything is copied;
        /// <c>true</c> merges into it and replaces the files that have the
        /// same name.
        /// </summary>
        public bool Overwrite { get; set; }

        /// <summary>
        /// Receives the bytes copied so far out of the bytes of the whole
        /// directory, subdirectories included. <c>null</c> = no reports.
        /// <para>
        /// The total is measured before the copy starts, by listing the
        /// directory once more; without a sink that listing is not made. It is
        /// the size the directory had at that moment: when files change
        /// during the copy, the reports follow what is being copied, and the
        /// last one always has the two numbers equal.
        /// </para>
        /// <para>
        /// A copy made by the storage service itself (same account, no bytes
        /// through this process) reports once per file copied. A driver that
        /// does not handle this option itself reports once, when the copy has
        /// finished.
        /// </para>
        /// </summary>
        public IProgress<TransferStatus> Progress { get; set; }
    }
}
