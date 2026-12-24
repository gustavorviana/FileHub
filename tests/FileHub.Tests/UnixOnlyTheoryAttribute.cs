namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Theory]</c> for behavior that only exists on Unix file systems
/// (permission bits). On Windows it is reported as skipped, not as passed.
/// </summary>
public sealed class UnixOnlyTheoryAttribute : TheoryAttribute
{
    public UnixOnlyTheoryAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "Unix permission bits do not exist on Windows.";
    }
}
