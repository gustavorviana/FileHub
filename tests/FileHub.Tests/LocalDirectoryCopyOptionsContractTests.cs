using FileHub.Local;

namespace FileHub.Tests;

public sealed class LocalDirectoryCopyOptionsContractTests : DirectoryCopyOptionsContractTests
{
    private readonly TempDirectory _temp = new();
    private readonly LocalFileHub _hub;

    public LocalDirectoryCopyOptionsContractTests()
    {
        _hub = new LocalFileHub(_temp.Path);
    }

    protected override DirectoryEntry Root => _hub.Root;

    public override void Dispose() => _temp.Dispose();
}
