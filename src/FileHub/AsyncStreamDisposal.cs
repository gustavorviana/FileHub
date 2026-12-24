using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FileHub
{
    /// <summary>
    /// Closes a write stream from an async path without falling back to
    /// synchronous I/O, on every target framework.
    /// </summary>
    internal static class AsyncStreamDisposal
    {
        /// <summary>
        /// Flushes and disposes <paramref name="stream"/> asynchronously. Not
        /// cancelable, like <c>Stream.DisposeAsync</c>: once the caller's
        /// writes are done (or have failed) the stream must still be closed.
        /// </summary>
        public static async Task DisposeAsyncCompat(this Stream stream)
        {
#if NET8_0_OR_GREATER
            await stream.DisposeAsync().ConfigureAwait(false);
#else
            // netstandard2.0 has no Stream.DisposeAsync, and a bare Dispose()
            // pushes whatever the stream still holds — the buffered tail of a
            // FileStream, the whole PutObject of an object-storage stream —
            // through synchronous I/O. FlushAsync drains it first, so the
            // Dispose that follows has nothing left to write. The stream is
            // disposed even when the flush fails, and the flush failure is
            // what the caller sees.
            try
            {
                await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                stream.Dispose();
            }
#endif
        }
    }
}
