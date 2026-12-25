namespace FileHub.Tests;

/// <summary>A progress sink that keeps nothing: it only makes a copy take the path with progress.</summary>
internal sealed class NoProgress : IProgress<TransferStatus>
{
    public void Report(TransferStatus value) { }
}
