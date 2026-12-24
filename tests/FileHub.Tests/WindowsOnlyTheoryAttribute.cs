namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Theory]</c> for behavior that only exists on Windows (file
/// attributes, alternate data streams, a copy made by <c>CopyFileEx</c>).
/// Elsewhere it is reported as skipped, not as passed.
/// </summary>
public sealed class WindowsOnlyTheoryAttribute : TheoryAttribute
{
    public WindowsOnlyTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "This behavior exists only on Windows.";
    }
}
