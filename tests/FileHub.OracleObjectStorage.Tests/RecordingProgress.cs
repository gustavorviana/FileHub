namespace FileHub.OracleObjectStorage.Tests;

/// <summary>
/// A progress sink that keeps every report, on the thread that makes it, so
/// the list is complete when the copy returns.
/// </summary>
internal sealed class RecordingProgress : IProgress<TransferStatus>
{
    private readonly List<TransferStatus> _reports = new();

    public IReadOnlyList<TransferStatus> Reports
    {
        get
        {
            lock (_reports)
                return _reports.ToArray();
        }
    }

    public void Report(TransferStatus value)
    {
        lock (_reports)
            _reports.Add(value);
    }
}
