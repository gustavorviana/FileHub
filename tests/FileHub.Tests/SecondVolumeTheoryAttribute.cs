namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Theory]</c> for behavior that needs two volumes (see
/// <see cref="SecondVolume"/>), optionally on one platform only. Where that
/// is not available it is reported as skipped, not as passed.
/// </summary>
public sealed class SecondVolumeTheoryAttribute : TheoryAttribute
{
    public SecondVolumeTheoryAttribute(TestPlatform platform = TestPlatform.Any)
    {
        if (platform == TestPlatform.Windows && !OperatingSystem.IsWindows())
            Skip = "This behavior exists only on Windows.";
        else if (platform == TestPlatform.Unix && OperatingSystem.IsWindows())
            Skip = "This behavior does not exist on Windows.";
        else if (!SecondVolume.IsAvailable)
            Skip = "No second volume is reachable on this machine.";
    }
}
