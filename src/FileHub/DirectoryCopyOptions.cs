using System;

namespace FileHub
{
    /// <summary>
    /// Options of a directory copy
    /// (<see cref="DirectoryEntry.CopyTo(DirectoryEntry, string, DirectoryCopyOptions)"/>
    /// and its asynchronous form).
    /// <para>
    /// <b>Setting <see cref="Progress"/> can cost more.</b> Without it a
    /// directory is copied the way its driver copies it by default. With it,
    /// the driver first lists the whole directory one more time to know the
    /// total, and a storage service that charges per request (Amazon S3,
    /// Oracle Object Storage) charges for those requests. Set it when the
    /// progress is going to be shown; leave it <c>null</c> otherwise.
    /// </para>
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
        /// directory, subdirectories included. <c>null</c> (the default) = no
        /// reports, and the copy is made the way the driver makes it by
        /// default.
        /// <para>
        /// <b>Cost.</b> A sink makes the driver list the whole directory one
        /// more time, before the copy starts, to measure the total. On a
        /// service that charges per request those requests are charged, and
        /// on a large directory they delay the start of the copy:
        /// </para>
        /// <list type="bullet">
        /// <item><description>Amazon S3 and Oracle Object Storage, copy inside
        /// the same account: one more listing of the prefix (on S3, one
        /// <c>LIST</c> request per thousand objects). On Oracle Object
        /// Storage the status of each copy is also asked for more often while
        /// it runs.</description></item>
        /// <item><description>Amazon S3 and Oracle Object Storage, copy to
        /// another driver or account: one more listing of each directory of
        /// the tree.</description></item>
        /// <item><description>FTP: one more listing of each directory of the
        /// tree. No charge, but more round trips.</description></item>
        /// <item><description>Local and memory: the directory listings are
        /// read once more. No requests.</description></item>
        /// </list>
        /// <para>
        /// Without a sink none of that happens: the copy makes the same
        /// requests as <see cref="DirectoryEntry.CopyTo(DirectoryEntry, string, bool)"/>.
        /// </para>
        /// <para>
        /// The total is the size the directory had when it was measured: when
        /// files change during the copy, the reports follow what is being
        /// copied, and the last one always has the two numbers equal.
        /// </para>
        /// <para>
        /// <b>Progress inside a file</b> depends on who copies. When the bytes
        /// pass through this process (Local, FTP, a copy to another driver)
        /// the count moves chunk by chunk. When the storage service makes the
        /// copy itself (same account):
        /// </para>
        /// <list type="bullet">
        /// <item><description>Oracle Object Storage: the count moves inside
        /// each file, as the service reports how far its copy is.</description></item>
        /// <item><description>Amazon S3: not supported. S3 does not report how
        /// far a copy is, so the count moves once per file, when that file is
        /// done. A directory of a few large files shows long pauses and then
        /// jumps. It is not an error.</description></item>
        /// </list>
        /// <para>
        /// A driver that does not handle this option itself reports once, when
        /// the copy has finished.
        /// </para>
        /// </summary>
        public IProgress<TransferStatus> Progress { get; set; }
    }
}
