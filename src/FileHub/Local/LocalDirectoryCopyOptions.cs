namespace FileHub.Local
{
    /// <summary>
    /// Options of a directory copy between two Local locations. Other
    /// destinations take <see cref="DirectoryCopyOptions.Overwrite"/> and
    /// <see cref="DirectoryCopyOptions.Progress"/> from it and ignore the
    /// rest.
    /// </summary>
    public class LocalDirectoryCopyOptions : DirectoryCopyOptions
    {
        /// <summary>
        /// What the copy of each file carries besides the content.
        /// <c>null</c> (the default) uses
        /// <see cref="LocalHubOptions.CopyMetadata"/> of the hub the directory
        /// belongs to and, when that is unset too, what the system's own copy
        /// carries.
        /// <para>
        /// It applies to the files. The directories of the copy are created
        /// as new ones: they do not take the times, permissions or access
        /// control of the directories they were copied from.
        /// </para>
        /// <para>
        /// A file whose metadata cannot be carried fails the copy at that
        /// file, with no copy of it left; the files copied before it stay.
        /// </para>
        /// </summary>
        /// <exception cref="System.NotSupportedException">
        /// Thrown by the copy, before it changes anything, when the value
        /// cannot be honored on this system (see <see cref="CopyMetadata"/>).
        /// </exception>
        public CopyMetadata? Metadata { get; set; }
    }
}
