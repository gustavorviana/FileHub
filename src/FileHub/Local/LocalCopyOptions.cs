namespace FileHub.Local
{
    /// <summary>
    /// Options of a copy or a move between two Local locations. Other
    /// destinations take <see cref="FileCopyOptions.Overwrite"/> and
    /// <see cref="FileCopyOptions.Progress"/> from it and ignore the rest.
    /// </summary>
    public class LocalCopyOptions : FileCopyOptions
    {
        /// <summary>
        /// What the copy carries besides the content. <c>null</c> (the
        /// default) uses <see cref="LocalHubOptions.CopyMetadata"/> of the hub
        /// the file belongs to and, when that is unset too, what the system's
        /// own copy carries.
        /// <para>
        /// A move inside one volume is a rename: the file keeps all it has,
        /// whatever is chosen here. The choice applies when the move has to
        /// copy the file.
        /// </para>
        /// </summary>
        /// <exception cref="System.NotSupportedException">
        /// Thrown by the copy, before it changes anything, when the value
        /// cannot be honored on this system (see <see cref="CopyMetadata"/>).
        /// </exception>
        public CopyMetadata? Metadata { get; set; }
    }
}
