namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Theory]</c> for behavior that only exists on Windows file systems
/// (file attributes). Elsewhere it is reported as skipped, not as passed.
/// </summary>
public sealed class WindowsOnlyTheoryAttribute : TheoryAttribute
{
    public WindowsOnlyTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Windows file attributes do not exist on this platform.";
    }
}
