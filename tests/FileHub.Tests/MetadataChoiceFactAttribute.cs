namespace FileHub.Tests;

/// <summary>
/// xUnit <c>[Fact]</c> for a copy that chooses its metadata. Where the build
/// under test refuses the choice (see <see cref="MetadataChoice"/>) it is
/// reported as skipped, not as passed.
/// </summary>
public sealed class MetadataChoiceFactAttribute : FactAttribute
{
    public MetadataChoiceFactAttribute()
    {
        if (!MetadataChoice.IsSupported)
            Skip = MetadataChoice.SkipReason;
    }
}
