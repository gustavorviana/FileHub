using System;

namespace FileHub
{
    /// <summary>
    /// Options of a copy or a move
    /// (<see cref="FileEntry.CopyTo(DirectoryEntry, string, FileCopyOptions)"/>,
    /// <see cref="FileEntry.MoveTo(DirectoryEntry, string, FileCopyOptions)"/> and
    /// their asynchronous forms).
    /// <para>
    /// Every driver honors <see cref="Overwrite"/> and <see cref="Progress"/>.
    /// A driver can add its own options in a subclass, passed through the same
    /// parameter: the driver of the file being copied reads the ones it knows,
    /// and the others never see them. See
    /// <see cref="Local.LocalCopyOptions"/>.
    /// </para>
    /// </summary>
    public class FileCopyOptions
    {
        /// <summary>
        /// Whether a file that already has the destination's name is replaced.
        /// <c>false</c> (the default) makes the operation fail with
        /// <see cref="FileAlreadyExistsException"/> instead.
        /// </summary>
        public bool Overwrite { get; set; }

        /// <summary>
        /// Receives the bytes transferred so far. <c>null</c> = no reports.
        /// <para>
        /// How often it is called depends on who copies. When the bytes pass
        /// through this process the reports follow them. When the storage service
        /// makes the copy itself, they follow what the service says: Oracle Object
        /// Storage reports how far its copy is, and Amazon S3 does not, so a copy
        /// S3 makes is reported once, when the file is done. That is not an error.
        /// </para>
        /// </summary>
        public IProgress<TransferStatus> Progress { get; set; }
    }
}
