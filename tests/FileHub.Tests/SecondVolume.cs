namespace FileHub.Tests;

/// <summary>
/// A folder on a volume other than the temp folder's, for the moves that
/// cannot be a rename. On Windows it is the administrative share of the temp
/// drive: the same disk, but reached through the network redirector, so
/// Windows treats it as another volume. On Linux it is <c>/dev/shm</c>, a
/// memory file system. <see cref="Root"/> is null where neither is usable.
/// </summary>
internal static class SecondVolume
{
    public static string? Root { get; } = Find();

    public static bool IsAvailable => Root != null;

    /// <summary>A new directory on the second volume, deleted on disposal.</summary>
    public static TempDirectory CreateDirectory() =>
        new(Root ?? throw new InvalidOperationException("No second volume on this machine."));

    private static string? Find()
    {
        if (OperatingSystem.IsWindows())
        {
            var temp = Path.GetFullPath(Path.GetTempPath());
            if (temp.Length < 3 || temp[1] != ':')
                return null;
            return Usable($@"\\localhost\{char.ToLowerInvariant(temp[0])}${temp.Substring(2)}");
        }

        return OperatingSystem.IsLinux() ? Usable("/dev/shm") : null;
    }

    private static string? Usable(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
                return null;
            var probe = Path.Combine(folder, "FileHubTests_probe_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return folder;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
