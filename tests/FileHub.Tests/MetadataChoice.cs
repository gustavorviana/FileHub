namespace FileHub.Tests;

/// <summary>
/// Whether the build under test can honor a choice of what a copy carries
/// (<c>CopyMetadata</c>) on this system. The netstandard2.0 build cannot
/// outside Windows: it has no way to read or set Unix permission bits.
/// </summary>
internal static class MetadataChoice
{
#if FILEHUB_NETSTANDARD
    public static bool IsSupported => OperatingSystem.IsWindows();
#else
    public static bool IsSupported => true;
#endif

    public const string SkipReason = "The netstandard2.0 build honors a choice of copy metadata on Windows only.";
}
