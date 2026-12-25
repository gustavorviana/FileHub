using System;

namespace FileHub.Local
{
    /// <summary>
    /// What a Local copy carries besides the content of the file. Set it for a
    /// whole hub (<see cref="LocalHubOptions.CopyMetadata"/>) or for one call
    /// (<see cref="LocalCopyOptions.Metadata"/>).
    /// <para>
    /// A value is a guarantee: the copy carries exactly what is named, on
    /// every system, and fails when it cannot, leaving no copy behind. Leave
    /// it unset (<c>null</c>) to carry what the system's own copy carries,
    /// best effort.
    /// </para>
    /// <list type="table">
    /// <listheader><term>Value</term><description>Windows / Linux / macOS</description></listheader>
    /// <item><term><see cref="Timestamps"/></term><description>last write time on all three</description></item>
    /// <item><term><see cref="Permissions"/></term><description>read-only, hidden and system attributes / permission bits / permission bits</description></item>
    /// <item><term><see cref="ExtendedAttributes"/></term><description>alternate data streams / <c>user.*</c> attributes / extended attributes</description></item>
    /// <item><term><see cref="AccessControl"/></term><description>the entries set on the file itself, not the inherited ones / POSIX access ACL / access control list</description></item>
    /// <item><term>unset (<c>null</c>)</term><description>write time, attributes and streams / write time and permission bits / all of it</description></item>
    /// </list>
    /// <para>
    /// The mark a system puts on a downloaded file is an extended attribute
    /// (<c>Zone.Identifier</c> on Windows, <c>com.apple.quarantine</c> on
    /// macOS): a copy without <see cref="ExtendedAttributes"/> does not have it.
    /// </para>
    /// <para>
    /// Outside Windows a copy is never left more open than its source,
    /// whatever is chosen here: without <see cref="Permissions"/> the copy gets
    /// the permission bits a new file would get, minus the ones the source
    /// does not have. On Linux and macOS <see cref="AccessControl"/> carries
    /// the permission bits too, since the list is defined over them.
    /// </para>
    /// </summary>
    [Flags]
    public enum CopyMetadata
    {
        /// <summary>The content only.</summary>
        None = 0,

        /// <summary>The last write time.</summary>
        Timestamps = 1,

        /// <summary>Who may read, write and run the file, as its own flags say.</summary>
        Permissions = 2,

        /// <summary>The named data kept beside the content.</summary>
        ExtendedAttributes = 4,

        /// <summary>The access control list.</summary>
        AccessControl = 8,

        /// <summary>All of the above.</summary>
        All = Timestamps | Permissions | ExtendedAttributes | AccessControl,
    }
}
