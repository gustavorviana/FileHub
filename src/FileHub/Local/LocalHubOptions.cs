namespace FileHub.Local
{
    /// <summary>Options of a <see cref="LocalFileHub"/>.</summary>
    public class LocalHubOptions
    {
        /// <summary>
        /// What copies of this hub's files carry besides the content, when the
        /// call does not say (<see cref="LocalCopyOptions.Metadata"/>): file
        /// copies, directory copies, and moves that have to copy. <c>null</c>
        /// (the default) carries what the system's own copy carries.
        /// <para>
        /// Between two hubs, the hub of the file being copied decides.
        /// </para>
        /// </summary>
        public CopyMetadata? CopyMetadata { get; set; }
    }
}
