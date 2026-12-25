namespace FileHub.Tests;

/// <summary>
/// Disposable helper that creates a unique temp directory for a test and
/// recursively deletes it on disposal. Use inside a try/finally.
/// </summary>
internal sealed class TempDirectory : IDisposable
{
    public string Path { get; }

    public TempDirectory()
        : this(System.IO.Path.GetTempPath())
    {
    }

    /// <summary>Creates the directory under <paramref name="basePath"/> instead of the temp folder.</summary>
    public TempDirectory(string basePath)
    {
        Path = System.IO.Path.Combine(basePath, "FileHubTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
        catch
        {
            // best-effort cleanup; tests should not fail due to leftover files
        }
    }
}
