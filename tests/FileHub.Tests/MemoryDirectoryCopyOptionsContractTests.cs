using FileHub.Memory;

namespace FileHub.Tests;

public sealed class MemoryDirectoryCopyOptionsContractTests : DirectoryCopyOptionsContractTests
{
    private readonly MemoryFileHub _hub = new();

    protected override DirectoryEntry Root => _hub.Root;
}
