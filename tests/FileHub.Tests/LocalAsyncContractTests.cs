using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FileHub.Local;
using FileHub.Memory;

namespace FileHub.Tests;

/// <summary>
/// Contract for the Local driver's async surface: every <c>*Async</c> member
/// that touches the file system must complete asynchronously — the blocking
/// System.IO call runs on the thread pool, never inline on the caller's
/// thread (in a desktop app, the UI thread). A member that does its I/O
/// inline returns an already-completed Task every single time, which is what
/// these tests detect. The same call tables also prove that a pre-canceled
/// token is honored before any I/O happens.
/// </summary>
public class LocalAsyncContractTests
{
    private delegate Task Call(LocalTree tree, CancellationToken ct);

    // A correct pool hop can, in principle, finish before the caller inspects
    // the Task (the calling thread got preempted). Inline I/O completes
    // synchronously every time, so a single pending observation proves the
    // member yields while a regression still fails deterministically.
    private const int MaxAttempts = 5;

    private static readonly IProgress<TransferStatus> NoOpProgress = new Progress();

    // Keys are the reflected signature (see Signature); a "#variant" suffix
    // marks an extra branch of the same member.
    private static readonly Dictionary<string, Call> DirectoryCalls = new(StringComparer.Ordinal)
    {
        ["ExistsAsync(CancellationToken)"] = (t, ct) => t.Root.ExistsAsync(ct),
        ["ExistsAsync(String, CancellationToken)"] = (t, ct) => t.Root.ExistsAsync("a.txt", ct),
        ["FileExistsAsync(String, CancellationToken)"] = (t, ct) => t.Root.FileExistsAsync("a.txt", ct),
        ["FileExistsAsync(String, CancellationToken)#nested"] = (t, ct) => t.Root.FileExistsAsync("sub/b.txt", ct),
        ["DirectoryExistsAsync(String, CancellationToken)"] = (t, ct) => t.Root.DirectoryExistsAsync("x", ct),
        ["TryOpenFileAsync(String, CancellationToken)"] = (t, ct) => t.Root.TryOpenFileAsync("a.txt", ct),
        ["TryOpenDirectoryAsync(String, CancellationToken)"] = (t, ct) => t.Root.TryOpenDirectoryAsync("x", ct),
        ["OpenFileAsync(String, CancellationToken)"] = (t, ct) => t.Root.OpenFileAsync("sub/b.txt", ct),
        ["OpenFileAsync(String, Boolean, CancellationToken)"] = (t, ct) => t.Root.OpenFileAsync("new/n.txt", true, ct),
        ["OpenDirectoryAsync(String, CancellationToken)"] = (t, ct) => t.Root.OpenDirectoryAsync("sub/inner", ct),
        ["OpenDirectoryAsync(String, Boolean, CancellationToken)"] = (t, ct) => t.Root.OpenDirectoryAsync("new/dir", true, ct),
        ["CreateFileAsync(String, CancellationToken)"] = (t, ct) => t.Root.CreateFileAsync("n.txt", ct),
        ["CreateFileAsync(String, CancellationToken)#nested"] = (t, ct) => t.Root.CreateFileAsync("new/n.txt", ct),
        ["CreateFileAsync(String, Boolean, CancellationToken)"] = (t, ct) => t.Root.CreateFileAsync("a.txt", true, ct),
        ["CreateFileAsync(String, Byte[], FileWriteOptions, CancellationToken)"] = (t, ct) => t.Root.CreateFileAsync("n.txt", Bytes("n"), null, ct),
        ["CreateDirectoryAsync(String, CancellationToken)"] = (t, ct) => t.Root.CreateDirectoryAsync("new/dir", ct),
        ["DeleteAsync(Boolean, CancellationToken)"] = (t, ct) => t.Sub.DeleteAsync(true, ct),
        ["DeleteAsync(String, Boolean, CancellationToken)"] = (t, ct) => t.Root.DeleteAsync("a.txt", false, ct),
        ["DeleteIfExistsAsync(String, CancellationToken)"] = (t, ct) => t.Root.DeleteIfExistsAsync("a.txt", ct),
        ["RenameAsync(String, CancellationToken)"] = (t, ct) => t.Sub.RenameAsync("renamed", ct),
        ["MoveToAsync(DirectoryEntry, String, Boolean, CancellationToken)"] = (t, ct) => t.Sub.MoveToAsync(t.Empty, "moved", false, ct),
        ["MoveToAsync(DirectoryEntry, String, Boolean, CancellationToken)#merge"] = (t, ct) => t.Sub.MoveToAsync(t.Root, "empty", true, ct),
        ["MoveToAsync(DirectoryEntry, String, Boolean, CancellationToken)#memory"] = (t, ct) => t.Sub.MoveToAsync(t.Memory, "moved", false, ct),
        ["CopyToAsync(DirectoryEntry, String, Boolean, CancellationToken)"] = (t, ct) => t.Sub.CopyToAsync(t.Empty, "copy", false, ct),
        ["CopyToAsync(DirectoryEntry, String, Boolean, CancellationToken)#memory"] = (t, ct) => t.Sub.CopyToAsync(t.Memory, "copy", false, ct),
        ["CopyToAsync(DirectoryEntry, String, DirectoryCopyOptions, CancellationToken)"] = (t, ct) => t.Sub.CopyToAsync(t.Empty, "copy", new DirectoryCopyOptions(), ct),
        ["CopyToAsync(DirectoryEntry, String, DirectoryCopyOptions, CancellationToken)#progress"] = (t, ct) => t.Sub.CopyToAsync(t.Empty, "copy", new LocalDirectoryCopyOptions { Progress = NoOpProgress }, ct),
        ["CopyToAsync(DirectoryEntry, String, DirectoryCopyOptions, CancellationToken)#memory"] = (t, ct) => t.Sub.CopyToAsync(t.Memory, "copy", new LocalDirectoryCopyOptions { Progress = NoOpProgress }, ct),
        ["GetFilesAsync(String, FileListOffset, Int32?, CancellationToken)"] = (t, ct) => FirstMoveNext(t.Root.GetFilesAsync("*", default, null, ct)),
        ["GetFilesAsync(String, FileListOffset, Int32?, CancellationToken)#paged"] = (t, ct) => FirstMoveNext(t.Sub.GetFilesAsync("*", 0, 1, ct)),
        ["GetDirectoriesAsync(String, CancellationToken)"] = (t, ct) => FirstMoveNext(t.Root.GetDirectoriesAsync("*", ct)),
        ["GetDirectoriesAsync(String, FileListOffset, Int32?, CancellationToken)"] = (t, ct) => FirstMoveNext(t.Root.GetDirectoriesAsync("*", 1, 1, ct)),
    };

    private static readonly Dictionary<string, Call> FileCalls = new(StringComparer.Ordinal)
    {
        ["ExistsAsync(CancellationToken)"] = (t, ct) => t.A.ExistsAsync(ct),
        ["GetReadStreamAsync(CancellationToken)"] = (t, ct) => DisposeResult(t.A.GetReadStreamAsync(ct)),
        ["GetWriteStreamAsync(FileWriteOptions, CancellationToken)"] = (t, ct) => DisposeResult(t.A.GetWriteStreamAsync(null, ct)),
        ["ReadAllTextAsync(CancellationToken)"] = (t, ct) => t.A.ReadAllTextAsync(ct),
        ["ReadAllTextAsync(Encoding, CancellationToken)"] = (t, ct) => t.A.ReadAllTextAsync(Encoding.UTF8, ct),
        ["ReadAllBytesAsync(CancellationToken)"] = (t, ct) => t.A.ReadAllBytesAsync(ct),
        ["SetTextAsync(String, Encoding, FileWriteOptions, CancellationToken)"] = (t, ct) => t.A.SetTextAsync("x", null, null, ct),
        ["SetBytesAsync(Byte[], FileWriteOptions, CancellationToken)"] = (t, ct) => t.A.SetBytesAsync(Bytes("x"), null, ct),
        ["CopyFromStreamAsync(Stream, FileWriteOptions, IProgress<TransferStatus>, CancellationToken)"] = (t, ct) => t.A.CopyFromStreamAsync(new MemoryStream(Bytes("x")), null, null, ct),
        ["CopyToStreamAsync(Stream, IProgress<TransferStatus>, CancellationToken)"] = (t, ct) => t.A.CopyToStreamAsync(new MemoryStream(), null, ct),
        ["DeleteAsync(CancellationToken)"] = (t, ct) => t.A.DeleteAsync(ct),
        ["RenameAsync(String, CancellationToken)"] = (t, ct) => t.A.RenameAsync("renamed.txt", ct),
        ["CopyToAsync(String, IProgress<TransferStatus>, Boolean, CancellationToken)"] = (t, ct) => t.A.CopyToAsync("copy.txt", null, false, ct),
        ["CopyToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)"] = (t, ct) => t.A.CopyToAsync(t.Sub, "copy.txt", null, false, ct),
        ["CopyToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)#overwrite"] = (t, ct) => t.A.CopyToAsync(t.Sub, "b.txt", null, true, ct),
        ["CopyToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)#nested"] = (t, ct) => t.A.CopyToAsync(t.Root, "new/a.txt", null, false, ct),
        ["CopyToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)#progress"] = (t, ct) => t.A.CopyToAsync(t.Sub, "copy.txt", NoOpProgress, false, ct),
        ["CopyToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)#memory"] = (t, ct) => t.A.CopyToAsync(t.Memory, "copy.txt", null, false, ct),
        ["MoveToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)"] = (t, ct) => t.A.MoveToAsync(t.Sub, "a.txt", null, false, ct),
        ["MoveToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)#progress"] = (t, ct) => t.A.MoveToAsync(t.Sub, "a.txt", NoOpProgress, false, ct),
        ["MoveToAsync(DirectoryEntry, String, IProgress<TransferStatus>, Boolean, CancellationToken)#memory"] = (t, ct) => t.A.MoveToAsync(t.Memory, "a.txt", null, false, ct),
        ["CopyToAsync(String, FileCopyOptions, CancellationToken)"] = (t, ct) => t.A.CopyToAsync("copy.txt", new FileCopyOptions(), ct),
        ["CopyToAsync(DirectoryEntry, String, FileCopyOptions, CancellationToken)"] = (t, ct) => t.A.CopyToAsync(t.Sub, "copy.txt", new FileCopyOptions(), ct),
        ["CopyToAsync(DirectoryEntry, String, FileCopyOptions, CancellationToken)#overwrite"] = (t, ct) => t.A.CopyToAsync(t.Sub, "b.txt", new FileCopyOptions { Overwrite = true }, ct),
        ["CopyToAsync(DirectoryEntry, String, FileCopyOptions, CancellationToken)#progress"] = (t, ct) => t.A.CopyToAsync(t.Sub, "copy.txt", new LocalCopyOptions { Progress = NoOpProgress }, ct),
        ["CopyToAsync(DirectoryEntry, String, FileCopyOptions, CancellationToken)#memory"] = (t, ct) => t.A.CopyToAsync(t.Memory, "copy.txt", new LocalCopyOptions(), ct),
        ["MoveToAsync(DirectoryEntry, String, FileCopyOptions, CancellationToken)"] = (t, ct) => t.A.MoveToAsync(t.Sub, "a.txt", new FileCopyOptions(), ct),
        ["MoveToAsync(DirectoryEntry, String, FileCopyOptions, CancellationToken)#progress"] = (t, ct) => t.A.MoveToAsync(t.Sub, "a.txt", new LocalCopyOptions { Progress = NoOpProgress }, ct),
        ["MoveToAsync(DirectoryEntry, String, FileCopyOptions, CancellationToken)#memory"] = (t, ct) => t.A.MoveToAsync(t.Memory, "a.txt", new LocalCopyOptions(), ct),
    };

    // GetMetadataAsync does no I/O on the Local driver (it returns an empty
    // snapshot), so it may complete synchronously. Remove it from this list
    // if Local ever reads metadata from disk.
    private static readonly string[] FileNoIo = { "GetMetadataAsync(CancellationToken)" };

    // AsReadOnly() wraps a Local entry; its read-side async members must
    // reach the Local implementation instead of the sync base defaults.
    private static readonly Dictionary<string, Call> ReadOnlyCalls = new(StringComparer.Ordinal)
    {
        ["Directory.ExistsAsync()"] = (t, ct) => t.Root.AsReadOnly().ExistsAsync(ct),
        ["Directory.OpenFileAsync"] = (t, ct) => t.Root.AsReadOnly().OpenFileAsync("sub/b.txt", ct),
        ["Directory.GetFilesAsync"] = (t, ct) => FirstMoveNext(t.Root.AsReadOnly().GetFilesAsync(cancellationToken: ct)),
        ["Directory.GetDirectoriesAsync"] = (t, ct) => FirstMoveNext(t.Root.AsReadOnly().GetDirectoriesAsync("*", ct)),
        ["Directory.GetDirectoriesAsync#paged"] = (t, ct) => FirstMoveNext(t.Root.AsReadOnly().GetDirectoriesAsync("*", 0, 1, ct)),
        ["File.ExistsAsync()"] = (t, ct) => t.A.AsReadOnly().ExistsAsync(ct),
        ["File.GetReadStreamAsync"] = (t, ct) => DisposeResult(t.A.AsReadOnly().GetReadStreamAsync(ct)),
        ["File.ReadAllTextAsync"] = (t, ct) => t.A.AsReadOnly().ReadAllTextAsync(ct),
    };

    private static readonly Dictionary<string, Call> AllCalls =
        DirectoryCalls.Select(kv => ("LocalDirectory." + kv.Key, kv.Value))
            .Concat(FileCalls.Select(kv => ("LocalFile." + kv.Key, kv.Value)))
            .Concat(ReadOnlyCalls.Select(kv => ("ReadOnly." + kv.Key, kv.Value)))
            .ToDictionary(p => p.Item1, p => p.Item2, StringComparer.Ordinal);

    public static IEnumerable<object[]> Calls() => AllCalls.Keys.Select(k => new object[] { k });

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task AsyncMember_DoesNotCompleteInline(string member)
    {
        var call = AllCalls[member];
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            using var tree = new LocalTree();

            var task = call(tree, CancellationToken.None);
            var completedInline = task.IsCompleted;
            await task; // a real failure of the call surfaces with its own exception

            if (!completedInline)
                return;
        }

        Assert.Fail($"{member} returned an already-completed Task on all {MaxAttempts} attempts: " +
                    "its I/O runs inline on the caller's thread.");
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task AsyncMember_PreCanceled_ThrowsWithoutSideEffects(string member)
    {
        using var tree = new LocalTree();
        var before = tree.Snapshot();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AllCalls[member](tree, cts.Token));

        Assert.Equal(before, tree.Snapshot());
    }

    [Fact]
    public void EveryPublicAsyncMember_IsCovered()
    {
        AssertCovered(typeof(LocalDirectory), DirectoryCalls.Keys, Array.Empty<string>());
        AssertCovered(typeof(LocalFile), FileCalls.Keys, FileNoIo);
    }

    [Fact]
    public void LocalDirectory_InheritsNoSyncBridge()
    {
        // DirectoryEntry's sync members are SyncBridge bridges into the async
        // ones. Local implements sync natively and its async overrides run the
        // sync implementation on the pool — so an inherited bridge would recurse
        // async -> bridge -> async until the pool starves. Only pure forwarders
        // to members Local overrides may be inherited.
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "OpenFile(String)", "OpenDirectory(String)", "ToString()",
        };

        var inherited = typeof(LocalDirectory)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.DeclaringType == typeof(DirectoryEntry)
                        && m.IsVirtual
                        && !m.IsSpecialName
                        && (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly)
                        && !IsAsync(m))
            .Select(Signature)
            .Where(s => !allowed.Contains(s))
            .ToList();

        Assert.True(inherited.Count == 0,
            "LocalDirectory inherits SyncBridge-backed sync members: " + string.Join("; ", inherited));
    }

    [Fact]
    public void BlockingOnAsyncMembers_FromSingleThreadContext_DoesNotDeadlock()
    {
        // Mimics a WPF/WinForms UI thread that blocks on a Local async call.
        // Any await inside the driver that resumed on the captured context
        // would deadlock here.
        using var tree = new LocalTree();
        using var ctx = new SyncBridgeDeadlockTests.SingleThreadSyncContext();

        var error = ctx.Run(() =>
        {
            tree.Root.CreateFileAsync("new/n.txt", Bytes("n")).GetAwaiter().GetResult();
            Assert.Equal("alpha", tree.A.ReadAllTextAsync().GetAwaiter().GetResult());
            tree.Sub.CopyToAsync(tree.Root, "copy").GetAwaiter().GetResult();
            tree.Root.OpenDirectory("copy").MoveToAsync(tree.Root, "empty", overwrite: true).GetAwaiter().GetResult();
            Assert.Equal(1, Count(tree.Root.GetFilesAsync()).GetAwaiter().GetResult());
        });

        Assert.Null(error);
    }

    // === Helpers ===

    private static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    // Completes synchronously exactly when the first MoveNextAsync did.
    private static Task FirstMoveNext<T>(IAsyncEnumerable<T> source)
    {
        var enumerator = source.GetAsyncEnumerator();
        return Drain(enumerator.MoveNextAsync(), enumerator);

        static async Task Drain(ValueTask<bool> first, IAsyncEnumerator<T> enumerator)
        {
            try { await first.ConfigureAwait(false); }
            finally { await enumerator.DisposeAsync().ConfigureAwait(false); }
        }
    }

    // The netstandard2.0 build has no IAsyncEnumerable: the listing members
    // return a materialized Task<IEnumerable<T>>, which is itself the pool hop.
    private static Task FirstMoveNext<T>(Task<IEnumerable<T>> source) => source;

    private static async Task DisposeResult(Task<Stream> opening)
    {
        using var _ = await opening.ConfigureAwait(false);
    }

    private static async Task<int> Count<T>(IAsyncEnumerable<T> source)
    {
        var n = 0;
        await foreach (var _ in source.ConfigureAwait(false))
            n++;
        return n;
    }

    private static async Task<int> Count<T>(Task<IEnumerable<T>> source)
        => (await source.ConfigureAwait(false)).Count();

    private static void AssertCovered(Type type, IEnumerable<string> keys, IEnumerable<string> noIo)
    {
        var expected = keys.Select(k => k.Split('#')[0]).Concat(noIo).ToHashSet(StringComparer.Ordinal);
        var actual = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => !m.IsSpecialName && IsAsync(m))
            .Select(Signature)
            .ToHashSet(StringComparer.Ordinal);

        Assert.True(actual.SetEquals(expected),
            $"{type.Name}: uncovered [{string.Join("; ", actual.Except(expected))}] " +
            $"stale [{string.Join("; ", expected.Except(actual))}]");
    }

    private static bool IsAsync(MethodInfo m)
    {
        if (m.Name.EndsWith("Async", StringComparison.Ordinal))
            return true;
        var r = m.ReturnType;
        return typeof(Task).IsAssignableFrom(r)
               || (r.IsGenericType && r.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>));
    }

    private static string Signature(MethodInfo m)
        => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => TypeName(p.ParameterType)))})";

    private static string TypeName(Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } underlying)
            return TypeName(underlying) + "?";
        if (!t.IsGenericType)
            return t.Name;
        return $"{t.Name[..t.Name.IndexOf('`')]}<{string.Join(", ", t.GetGenericArguments().Select(TypeName))}>";
    }

    private sealed class Progress : IProgress<TransferStatus>
    {
        public void Report(TransferStatus value) { }
    }

    /// <summary>
    /// Fresh Local tree per call, arranged with System.IO directly:
    /// <c>a.txt</c>, <c>sub/b.txt</c>, <c>sub/inner/c.txt</c>, <c>empty/</c>,
    /// plus a Memory root for the cross-driver branches.
    /// </summary>
    private sealed class LocalTree : IDisposable
    {
        private readonly TempDirectory _temp = new();
        private readonly MemoryFileHub _memory = new();

        public DirectoryEntry Root { get; }
        public DirectoryEntry Sub { get; }
        public DirectoryEntry Empty { get; }
        public FileEntry A { get; }
        public DirectoryEntry Memory => _memory.Root;

        public LocalTree()
        {
            var root = _temp.Path;
            File.WriteAllText(Path.Combine(root, "a.txt"), "alpha");
            Directory.CreateDirectory(Path.Combine(root, "sub", "inner"));
            File.WriteAllText(Path.Combine(root, "sub", "b.txt"), "beta");
            File.WriteAllText(Path.Combine(root, "sub", "inner", "c.txt"), "gamma");
            Directory.CreateDirectory(Path.Combine(root, "empty"));

            Root = new LocalFileHub(root).Root;
            Sub = Root.OpenDirectory("sub");
            Empty = Root.OpenDirectory("empty");
            A = Root.OpenFile("a.txt");
        }

        // Relative paths plus a content hash for every entry on both sides.
        public List<string> Snapshot()
        {
            var entries = new List<string>();
            foreach (var path in Directory.EnumerateFileSystemEntries(_temp.Path, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(_temp.Path, path);
                entries.Add(Directory.Exists(path) ? "d:" + rel : $"f:{rel}:{Hash(File.ReadAllBytes(path))}");
            }
            AddMemory(_memory.Root, "", entries);
            entries.Sort(StringComparer.Ordinal);
            return entries;
        }

        private static void AddMemory(DirectoryEntry dir, string prefix, List<string> entries)
        {
            foreach (var f in dir.GetFiles())
                entries.Add($"m:f:{prefix}{f.Name}:{Hash(f.ReadAllBytes())}");
            foreach (var d in dir.GetDirectories())
            {
                entries.Add($"m:d:{prefix}{d.Name}");
                AddMemory(d, prefix + d.Name + "/", entries);
            }
        }

        private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        public void Dispose() => _temp.Dispose();
    }
}
