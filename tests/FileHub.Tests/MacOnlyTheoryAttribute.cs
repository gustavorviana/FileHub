namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Theory]</c> for behavior that only exists on macOS (extended
/// attributes and access control lists carried by its own copy routine).
/// Elsewhere it is reported as skipped, not as passed.
/// </summary>
public sealed class MacOnlyTheoryAttribute : TheoryAttribute
{
    public MacOnlyTheoryAttribute()
    {
        if (!OperatingSystem.IsMacOS())
            Skip = "This behavior exists only on macOS.";
    }
}
