namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Fact]</c> for behavior that only exists on Windows. Elsewhere it
/// is reported as skipped, not as passed.
/// </summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "This behavior exists only on Windows.";
    }
}
