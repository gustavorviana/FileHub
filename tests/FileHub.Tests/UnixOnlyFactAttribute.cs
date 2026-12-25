namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Fact]</c> for behavior that does not exist on Windows. There it
/// is reported as skipped, not as passed.
/// </summary>
public sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "This behavior does not exist on Windows.";
    }
}
