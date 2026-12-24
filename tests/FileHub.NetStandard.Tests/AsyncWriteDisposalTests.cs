using System.Text;

namespace FileHub.NetStandard.Tests;

/// <summary>
/// netstandard2.0 has no <c>Stream.DisposeAsync</c>, so the async write
/// helpers of <see cref="FileEntry"/> can only close a stream with the
/// synchronous <c>Dispose()</c>. Whatever the stream still buffers at that
/// point is written synchronously — a FileStream's tail, or the whole upload
/// of an object-storage stream. These tests pin the contract that keeps the
/// async paths asynchronous: pending bytes leave through an awaited
/// <c>FlushAsync</c>, and <c>Dispose()</c> finds nothing left to write.
/// </summary>
public class AsyncWriteDisposalTests
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("payload");

    [Fact]
    public async Task SetBytesAsync_FlushesAsynchronouslyBeforeDispose()
    {
        var file = new RecordingFile("a.bin");

        await file.SetBytesAsync(Payload);

        AssertClosedWithoutSyncIo(file.WriteStream, Payload);
    }

    [Fact]
    public async Task SetTextAsync_FlushesAsynchronouslyBeforeDispose()
    {
        var file = new RecordingFile("a.txt");

        await file.SetTextAsync("payload");

        AssertClosedWithoutSyncIo(file.WriteStream, Payload);
    }

    [Fact]
    public async Task CopyFromStreamAsync_FlushesAsynchronouslyBeforeDispose()
    {
        var file = new RecordingFile("a.bin");

        await file.CopyFromStreamAsync(new MemoryStream(Payload));

        AssertClosedWithoutSyncIo(file.WriteStream, Payload);
    }

    [Fact]
    public async Task CopyToAsync_FlushesTheDestinationAsynchronouslyBeforeDispose()
    {
        var source = new RecordingFile("a.bin", Payload);
        var destination = new RecordingDirectory();

        await source.CopyToAsync(destination, "copy.bin");

        AssertClosedWithoutSyncIo(destination.Created!.WriteStream, Payload);
    }

    [Fact]
    public async Task CopyFromStreamAsync_SourceFails_StillClosesTheStreamWithoutSyncIo()
    {
        // Same close sequence as Stream.DisposeAsync on net8.0, failure or not.
        var file = new RecordingFile("a.bin");

        var ex = await Assert.ThrowsAsync<IOException>(() => file.CopyFromStreamAsync(new FailingReadStream()));

        Assert.Equal("source failed", ex.Message);
        Assert.True(file.WriteStream.IsDisposed);
        Assert.Equal(0, file.WriteStream.PendingAtDispose);
        Assert.DoesNotContain("Flush", file.WriteStream.Calls);
        Assert.DoesNotContain("Write", file.WriteStream.Calls);
    }

    [Fact]
    public async Task SetBytesAsync_FlushFails_SurfacesTheFailureAndStillDisposes()
    {
        // A flush that cannot commit must reach the caller — and must not
        // leak the stream.
        var file = new RecordingFile("a.bin") { FlushAsyncFailure = new IOException("disk full") };

        var ex = await Assert.ThrowsAsync<IOException>(() => file.SetBytesAsync(Payload));

        Assert.Equal("disk full", ex.Message);
        Assert.True(file.WriteStream.IsDisposed);
    }

    [Fact]
    public async Task SetBytesAsync_CanceledAfterTheWrite_DoesNotCancelTheFlush()
    {
        // Once every byte was accepted the close is past the point of no
        // return: the flush takes no token, like Stream.DisposeAsync. A late
        // cancel therefore can't report a canceled write that Dispose would
        // then complete anyway.
        using var cts = new CancellationTokenSource();
        var file = new RecordingFile("a.bin");

        var write = file.SetBytesAsync(Payload, cancellationToken: cts.Token);
        cts.Cancel();
        await write;

        AssertClosedWithoutSyncIo(file.WriteStream, Payload);
    }

    private static void AssertClosedWithoutSyncIo(RecordingStream stream, byte[] expected)
    {
        Assert.Equal(expected, stream.Content);
        Assert.True(stream.IsDisposed);
        // Nothing was left for the synchronous Dispose to write...
        Assert.Equal(0, stream.PendingAtDispose);
        // ...and nothing was written or flushed through the sync API either.
        Assert.DoesNotContain("Write", stream.Calls);
        Assert.DoesNotContain("Flush", stream.Calls);
        Assert.Equal(new[] { "FlushAsync", "Dispose" }, stream.Calls.Skip(stream.Calls.Count - 2));
    }
}
