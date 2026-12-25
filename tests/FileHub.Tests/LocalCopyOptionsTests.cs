using FileHub.Local;
using FileHub.Memory;
using CopyKind = FileHub.Tests.LocalCopyTraitsTests.CopyKind;

namespace FileHub.Tests;

/// <summary>
/// The copy and move overloads that take options, and the choice of what a
/// Local copy carries as far as every system shares it: the last write time,
/// who decides (the call, then the hub, then the system) and what happens
/// when a choice cannot be honored.
/// </summary>
public class LocalCopyOptionsTests
{
    private static readonly DateTime Written = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private static DirectoryEntry NewRoot(TempDirectory temp) => new LocalFileHub(temp.Path).Root;

    private static FileEntry NewFile(DirectoryEntry directory, string name, string content = "data")
    {
        var file = directory.CreateFile(name);
        file.SetText(content);
        File.SetLastWriteTimeUtc(file.Path, Written);
        return file;
    }

    private static void AssertWriteTimeKept(bool kept, string path)
    {
        var actual = File.GetLastWriteTimeUtc(path);
        if (kept)
            Assert.Equal(Written, actual);
        else
            Assert.True(actual > Written.AddYears(1), $"the copy has the write time of its source: {actual:O}");
    }

    // === Options every driver honors ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyTo_WithOptions_WithoutOverwrite_OntoAnExistingFile_Throws_AndKeepsIt(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt", "new");
        NewFile(root, "b.txt", "kept");
        var options = new FileCopyOptions();

        if (async)
            await Assert.ThrowsAsync<FileAlreadyExistsException>(() => file.CopyToAsync(root, "b.txt", options));
        else
            Assert.Throws<FileAlreadyExistsException>(() => file.CopyTo(root, "b.txt", options));

        Assert.Equal("kept", File.ReadAllText(Path.Combine(temp.Path, "b.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyTo_WithOptions_Overwriting_ReplacesTheDestination(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt", "new");
        NewFile(root, "b.txt", "old");
        var options = new FileCopyOptions { Overwrite = true };

        var copy = async ? await file.CopyToAsync(root, "b.txt", options) : file.CopyTo(root, "b.txt", options);

        Assert.Equal("new", copy.ReadAllText());
        Assert.Equal("new", File.ReadAllText(file.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyTo_WithOptions_ReportsProgress(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.bin");
        var length = FileEntry.ReadBufferSize + 7;
        file.SetBytes(new byte[length]);
        var reports = new List<TransferStatus>();
        var options = new FileCopyOptions { Progress = new SynchronousProgress(reports) };

        if (async)
            await file.CopyToAsync(root, "b.bin", options);
        else
            file.CopyTo(root, "b.bin", options);

        Assert.NotEmpty(reports);
        Assert.Equal(length, reports[^1].BytesTransferred);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyTo_WithNullOptions_CopiesWithTheDefaults(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt");
        FileCopyOptions? none = null;

        var copy = async ? await file.CopyToAsync(root, "b.txt", none!) : file.CopyTo(root, "b.txt", none!);

        Assert.Equal("data", copy.ReadAllText());
        if (async)
            await Assert.ThrowsAsync<FileAlreadyExistsException>(() => file.CopyToAsync(root, "b.txt", none!));
        else
            Assert.Throws<FileAlreadyExistsException>(() => file.CopyTo(root, "b.txt", none!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyTo_ANewName_WithOptions_CopiesBesideTheFile(bool async)
    {
        using var temp = new TempDirectory();
        var directory = NewRoot(temp).CreateDirectory("sub");
        var file = NewFile(directory, "a.txt");
        var options = new LocalCopyOptions();

        var copy = async ? await file.CopyToAsync("b.txt", options) : file.CopyTo("b.txt", options);

        Assert.Equal(Path.Combine(temp.Path, "sub", "b.txt"), copy.Path);
        Assert.Equal("data", copy.ReadAllText());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task MoveTo_WithOptions_MovesTheFile(bool async, bool withProgress)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt", "new");
        var sourcePath = file.Path;
        var destination = root.CreateDirectory("dst");
        NewFile(destination, "a.txt", "old");
        var options = new FileCopyOptions { Overwrite = true, Progress = withProgress ? new NoProgress() : null };

        var moved = async ? await file.MoveToAsync(destination, "a.txt", options) : file.MoveTo(destination, "a.txt", options);

        Assert.False(File.Exists(sourcePath));
        Assert.Equal("new", moved.ReadAllText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveTo_WithOptions_WithoutOverwrite_OntoAnExistingFile_Throws_AndKeepsBoth(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt", "new");
        var destination = root.CreateDirectory("dst");
        NewFile(destination, "a.txt", "kept");
        var options = new FileCopyOptions();

        if (async)
            await Assert.ThrowsAsync<FileAlreadyExistsException>(() => file.MoveToAsync(destination, "a.txt", options));
        else
            Assert.Throws<FileAlreadyExistsException>(() => file.MoveTo(destination, "a.txt", options));

        Assert.Equal("new", File.ReadAllText(file.Path));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(temp.Path, "dst", "a.txt")));
    }

    // === The Local choice and the other drivers ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyTo_AnotherDriver_IgnoresTheLocalChoice(bool async)
    {
        using var temp = new TempDirectory();
        var file = NewFile(NewRoot(temp), "a.txt");
        var memory = new MemoryFileHub().Root;
        var options = new LocalCopyOptions { Metadata = CopyMetadata.All };

        var copy = async ? await file.CopyToAsync(memory, "a.txt", options) : file.CopyTo(memory, "a.txt", options);

        Assert.Equal("data", copy.ReadAllText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyTo_FromAnotherDriver_IgnoresTheLocalChoice(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = new MemoryFileHub().Root.CreateFile("a.txt");
        file.SetText("data");
        var options = new LocalCopyOptions { Metadata = CopyMetadata.All, Overwrite = true };

        var copy = async ? await file.CopyToAsync(root, "a.txt", options) : file.CopyTo(root, "a.txt", options);

        Assert.Equal("data", File.ReadAllText(copy.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MoveTo_AnotherDriver_IgnoresTheLocalChoice(bool async)
    {
        using var temp = new TempDirectory();
        var file = NewFile(NewRoot(temp), "a.txt");
        var sourcePath = file.Path;
        var memory = new MemoryFileHub().Root;
        var options = new LocalCopyOptions { Metadata = CopyMetadata.All };

        var moved = async ? await file.MoveToAsync(memory, "a.txt", options) : file.MoveTo(memory, "a.txt", options);

        Assert.Equal("data", moved.ReadAllText());
        Assert.False(File.Exists(sourcePath));
    }

    // === What is carried: the part every system shares ===

    [MetadataChoiceTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithTimestamps_KeepsTheLastWriteTime(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt");

        var copy = await CopyWith.Copy(kind, file, root, "b.txt", CopyMetadata.Timestamps);

        Assert.Equal("data", File.ReadAllText(copy.Path));
        AssertWriteTimeKept(true, copy.Path);
    }

    [MetadataChoiceTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithNone_CarriesTheContentOnly(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt");

        var copy = await CopyWith.Copy(kind, file, root, "b.txt", CopyMetadata.None);

        Assert.Equal("data", File.ReadAllText(copy.Path));
        AssertWriteTimeKept(false, copy.Path);
    }

    [MetadataChoiceTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_Overwriting_WithAChoice_ReplacesTheDestination(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt", "new");
        root.CreateFile("b.txt").SetText("a longer text that was here before");

        var copy = await CopyWith.Copy(kind, file, root, "b.txt", CopyMetadata.Timestamps, overwrite: true);

        Assert.Equal("new", File.ReadAllText(copy.Path));
        AssertWriteTimeKept(true, copy.Path);
    }

    // === Who decides ===

    [MetadataChoiceTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task TheHubsChoice_AppliesToACopyThatDoesNotSay(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.None }).Root;
        var file = NewFile(root.CreateDirectory("sub"), "a.txt");
        var progress = CopyWith.HasProgress(kind) ? new NoProgress() : null;

        // The overloads without options, and the ones with options that leave the choice unset.
        var plain = CopyWith.IsAsync(kind)
            ? await file.CopyToAsync(root, "plain.txt", progress, overwrite: false)
            : file.CopyTo(root, "plain.txt", progress, overwrite: false);
        var unset = await CopyWith.Copy(kind, file, root, "unset.txt", metadata: null);

        AssertWriteTimeKept(false, plain.Path);
        AssertWriteTimeKept(false, unset.Path);
    }

    [MetadataChoiceTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
    public async Task TheCallsChoice_WinsOverTheHubs(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.None }).Root;
        var file = NewFile(root, "a.txt");

        var copy = await CopyWith.Copy(kind, file, root, "b.txt", CopyMetadata.Timestamps);

        AssertWriteTimeKept(true, copy.Path);
    }

    [MetadataChoiceTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
    public async Task BetweenTwoHubs_TheHubOfTheFileDecides(CopyKind kind)
    {
        using var temp = new TempDirectory();
        using var other = new TempDirectory();
        var source = new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.None }).Root;
        var destination = new LocalFileHub(other.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.Timestamps }).Root;
        var file = NewFile(source, "a.txt");

        var copy = await CopyWith.Copy(kind, file, destination, "b.txt", metadata: null);

        AssertWriteTimeKept(false, copy.Path);
    }

    [MetadataChoiceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryCopy_UsesTheHubsChoice(bool async)
    {
        using var temp = new TempDirectory();
        var root = new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.None }).Root;
        var directory = root.CreateDirectory("source");
        NewFile(directory.CreateDirectory("inner"), "a.txt");

        var copy = async ? await directory.CopyToAsync(root, "copy") : directory.CopyTo(root, "copy");

        var copied = Path.Combine(copy.Path, "inner", "a.txt");
        Assert.Equal("data", File.ReadAllText(copied));
        AssertWriteTimeKept(false, copied);
    }

    [MetadataChoiceFact]
    public void TheHub_ReadsItsOptionsOnce()
    {
        using var temp = new TempDirectory();
        var options = new LocalHubOptions { CopyMetadata = CopyMetadata.None };
        var root = new LocalFileHub(temp.Path, options).Root;
        var file = NewFile(root, "a.txt");

        options.CopyMetadata = CopyMetadata.Timestamps;
        var copy = file.CopyTo(root, "b.txt");

        AssertWriteTimeKept(false, copy.Path);
    }

    [MetadataChoiceTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_ThroughAReadOnlyView_HonorsTheChoice(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var view = NewFile(root, "a.txt").AsReadOnly();
        var options = new LocalCopyOptions { Metadata = CopyMetadata.None };

        var copy = async ? await view.CopyToAsync(root, "b.txt", options) : view.CopyTo(root, "b.txt", options);

        Assert.Equal("data", File.ReadAllText(copy.Path));
        AssertWriteTimeKept(false, copy.Path);
    }

    // === Moves ===

    // A rename keeps all a file has: the choice is about copies.
    [MetadataChoiceTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
    public async Task Move_InsideAVolume_WithoutProgress_IsARename_WhateverIsChosen(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt");
        var sourcePath = file.Path;

        var moved = await CopyWith.Move(kind, file, root.CreateDirectory("dst"), "a.txt", CopyMetadata.None);

        Assert.False(File.Exists(sourcePath));
        AssertWriteTimeKept(true, moved.Path);
    }

    [MetadataChoiceTheory(needsSecondVolume: true)]
    [InlineData(CopyKind.Sync, CopyMetadata.None)]
    [InlineData(CopyKind.SyncWithProgress, CopyMetadata.None)]
    [InlineData(CopyKind.Async, CopyMetadata.None)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.None)]
    [InlineData(CopyKind.Sync, CopyMetadata.Timestamps)]
    [InlineData(CopyKind.SyncWithProgress, CopyMetadata.Timestamps)]
    [InlineData(CopyKind.Async, CopyMetadata.Timestamps)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.Timestamps)]
    public async Task Move_AcrossVolumes_CarriesWhatWasChosen(CopyKind kind, CopyMetadata metadata)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewFile(NewRoot(temp), "a.txt");
        var sourcePath = file.Path;

        var moved = await CopyWith.Move(kind, file, NewRoot(other), "a.txt", metadata);

        Assert.False(File.Exists(sourcePath));
        Assert.Equal("data", File.ReadAllText(moved.Path));
        AssertWriteTimeKept(metadata.HasFlag(CopyMetadata.Timestamps), moved.Path);
    }

    // === A choice that cannot be honored ===

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnknownChoice_IsRefused_BeforeAnythingChanges(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt");
        var options = new LocalCopyOptions { Metadata = (CopyMetadata)64 };

        if (async)
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => file.CopyToAsync(root, "new/b.txt", options));
        else
            Assert.Throws<ArgumentOutOfRangeException>(() => file.CopyTo(root, "new/b.txt", options));

        Assert.False(Directory.Exists(Path.Combine(temp.Path, "new")));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = (CopyMetadata)64 }));
    }

#if FILEHUB_NETSTANDARD
    // This build cannot read or set Unix permission bits, so outside Windows
    // it cannot promise what a copy carries, and says so instead of guessing.
    [UnixOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutsideWindows_ThisBuildRefusesAChoice_BeforeAnythingChanges(bool async)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFile(root, "a.txt");
        var sourcePath = file.Path;
        var options = new LocalCopyOptions { Metadata = CopyMetadata.Timestamps };

        if (async)
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => file.CopyToAsync(root, "new/b.txt", options));
            await Assert.ThrowsAsync<NotSupportedException>(() => file.MoveToAsync(root, "new/b.txt", options));
        }
        else
        {
            Assert.Throws<NotSupportedException>(() => file.CopyTo(root, "new/b.txt", options));
            Assert.Throws<NotSupportedException>(() => file.MoveTo(root, "new/b.txt", options));
        }

        Assert.False(Directory.Exists(Path.Combine(temp.Path, "new")));
        Assert.True(File.Exists(sourcePath));
        Assert.Throws<NotSupportedException>(
            () => new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.Timestamps }));
    }
#endif

    // Reports on the thread that copies, so the list is complete when the copy returns.
    private sealed class SynchronousProgress : IProgress<TransferStatus>
    {
        private readonly List<TransferStatus> _reports;

        public SynchronousProgress(List<TransferStatus> reports) => _reports = reports;

        public void Report(TransferStatus value)
        {
            lock (_reports)
                _reports.Add(value);
        }
    }
}
