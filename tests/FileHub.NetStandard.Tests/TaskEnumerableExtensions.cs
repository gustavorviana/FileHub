namespace FileHub.NetStandard.Tests;

/// <summary>
/// The netstandard2.0 build has no <c>IAsyncEnumerable</c>: its listing
/// members return a materialized <c>Task&lt;IEnumerable&lt;T&gt;&gt;</c>. This
/// adapter lets the shared tests keep their <c>await foreach</c> over a
/// listing on both builds.
/// </summary>
internal static class TaskEnumerableExtensions
{
    public static IAsyncEnumerator<T> GetAsyncEnumerator<T>(this Task<IEnumerable<T>> source, CancellationToken cancellationToken = default)
        => Iterate(source).GetAsyncEnumerator(cancellationToken);

    private static async IAsyncEnumerable<T> Iterate<T>(Task<IEnumerable<T>> source)
    {
        foreach (var item in await source.ConfigureAwait(false))
            yield return item;
    }
}
