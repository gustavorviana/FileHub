namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Theory]</c> for a copy that chooses its metadata, optionally
/// across two volumes. Where the build under test refuses the choice (see
/// <see cref="MetadataChoice"/>), or the second volume is missing, it is
/// reported as skipped, not as passed.
/// </summary>
public sealed class MetadataChoiceTheoryAttribute : TheoryAttribute
{
    public MetadataChoiceTheoryAttribute(bool needsSecondVolume = false)
    {
        if (!MetadataChoice.IsSupported)
            Skip = MetadataChoice.SkipReason;
        else if (needsSecondVolume && !SecondVolume.IsAvailable)
            Skip = "No second volume is reachable on this machine.";
    }
}
