namespace FileHub.NetStandard.Tests;

/// <summary>
/// Write stream that records how it was driven: which calls did I/O
/// synchronously, and how many written bytes were still pending (not yet
/// pushed out by a flush) at the moment it was disposed.
/// </summary>
internal sealed class RecordingStream : Stream
{
    private readonly MemoryStream _content = new();
    private long _pending;

    public List<string> Calls { get; } = new();

    /// <summary>Bytes written but not flushed when Dispose ran; -1 until disposed.</summary>
    public long PendingAtDispose { get; private set; } = -1;

    public bool IsDisposed => PendingAtDispose >= 0;

    /// <summary>When set, <see cref="FlushAsync"/> fails with it.</summary>
    public Exception? FlushAsyncFailure { get; set; }

    public byte[] Content => _content.ToArray();

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _content.Length;
    public override long Position { get => _content.Position; set => throw new NotSupportedException(); }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Calls.Add("Write");
        _content.Write(buffer, offset, count);
        _pending += count;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls.Add("WriteAsync");
        _content.Write(buffer, offset, count);
        _pending += count;
        return Task.CompletedTask;
    }

    public override void Flush()
    {
        Calls.Add("Flush");
        _pending = 0;
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        Calls.Add("FlushAsync");
        // Complete asynchronously: a caller that starts the flush without
        // awaiting it reaches Dispose with the bytes still pending.
        await Task.Yield();
        if (FlushAsyncFailure != null)
            throw FlushAsyncFailure;
        _pending = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            Calls.Add("Dispose");
            PendingAtDispose = _pending;
        }
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
