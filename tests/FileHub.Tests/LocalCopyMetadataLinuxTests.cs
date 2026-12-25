using System.Runtime.Versioning;
using FileHub.Local;
using CopyKind = FileHub.Tests.LocalCopyTraitsTests.CopyKind;

namespace FileHub.Tests;

/// <summary>
/// What a Local copy carries on Linux: the permission bits, the POSIX access
/// control list and the <c>user.*</c> extended attributes, and the rule that
/// a copy is never left more open than its source. The netstandard2.0 build
/// refuses a choice of metadata outside Windows (see
/// <see cref="LocalCopyOptionsTests"/>), so these run on the net8.0 build.
/// </summary>
[UnsupportedOSPlatform("windows")]
public class LocalCopyMetadataLinuxTests
{
#if !FILEHUB_NETSTANDARD
    private static readonly DateTime Written = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode GroupBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute;

    private const UnixFileMode EveryoneReadWrite =
        UnixFileMode.UserRead | UnixFileMode.UserWrite
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

    // What a file gets with LinuxXattr.SampleAcl: the group bits hold the mask.
    private const UnixFileMode ModeWithSampleAcl = OwnerOnly | UnixFileMode.GroupRead;

    private const string Note = "user.filehub.note";

    private static DirectoryEntry NewRoot(TempDirectory temp) => new LocalFileHub(temp.Path).Root;

    // The bits the system gives a new file here: 0666 minus the umask.
    private static UnixFileMode ModeOfANewFile(TempDirectory temp)
    {
        var probe = Path.Combine(temp.Path, "probe-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(probe, "probe");
        var mode = File.GetUnixFileMode(probe);
        File.Delete(probe);
        return mode;
    }

    public static IEnumerable<object[]> ChoicesAndKinds()
    {
        var choices = new[]
        {
            CopyMetadata.None,
            CopyMetadata.Timestamps,
            CopyMetadata.Permissions,
            CopyMetadata.ExtendedAttributes,
            CopyMetadata.AccessControl,
            CopyMetadata.Timestamps | CopyMetadata.Permissions,
            CopyMetadata.Timestamps | CopyMetadata.ExtendedAttributes,
            CopyMetadata.Permissions | CopyMetadata.ExtendedAttributes,
            CopyMetadata.All,
        };

        foreach (var choice in choices)
            foreach (var kind in Enum.GetValues<CopyKind>())
                yield return new object[] { choice, kind };
    }

    [LinuxAttributesTheory]
    [MemberData(nameof(ChoicesAndKinds))]
    public async Task Copy_CarriesExactlyWhatWasChosen(CopyMetadata choice, CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("source.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, Note, "kept"u8.ToArray());
        File.SetUnixFileMode(file.Path, EveryoneReadWrite);
        File.SetLastWriteTimeUtc(file.Path, Written);

        var copy = await CopyWith.Copy(kind, file, root.CreateDirectory("dst"), "copy.txt", choice);

        Assert.Equal("data", File.ReadAllText(copy.Path));

        var writeTime = File.GetLastWriteTimeUtc(copy.Path);
        if (choice.HasFlag(CopyMetadata.Timestamps))
            Assert.Equal(Written, writeTime);
        else
            Assert.True(writeTime > Written.AddYears(1), $"write time carried: {writeTime:O}");

        // The list is defined over the bits, so it carries them. Without
        // either, the copy has what a new file gets and the source also has.
        var carriesBits = choice.HasFlag(CopyMetadata.Permissions) || choice.HasFlag(CopyMetadata.AccessControl);
        Assert.Equal(carriesBits ? EveryoneReadWrite : EveryoneReadWrite & ModeOfANewFile(temp), File.GetUnixFileMode(copy.Path));

        Assert.Equal(choice.HasFlag(CopyMetadata.ExtendedAttributes) ? "kept"u8.ToArray() : null, LinuxXattr.Get(copy.Path, Note));
    }

    // === Never more open than the source ===

    // With a list, the group bits are the list's mask, not what the owning
    // group may do. Taken along without the list they would open the copy to
    // that group.
    [LinuxAttributesTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithoutAChoice_OfAFileWithAnAccessControlList_DoesNotOpenItToTheOwningGroup(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("secret.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, LinuxXattr.AccessAcl, LinuxXattr.SampleAcl);
        Assert.Equal(ModeWithSampleAcl, File.GetUnixFileMode(file.Path));

        var copy = await CopyWith.Copy(kind, file, root, "copy.txt", metadata: null);

        Assert.Equal("data", File.ReadAllText(copy.Path));
        Assert.Null(LinuxXattr.Get(copy.Path, LinuxXattr.AccessAcl));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(copy.Path));
    }

    [LinuxAttributesTheory]
    [InlineData(CopyKind.Sync, CopyMetadata.Permissions)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.Permissions)]
    [InlineData(CopyKind.Sync, CopyMetadata.None)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.None)]
    public async Task Copy_WithoutTheList_OfAFileWithOne_DoesNotOpenItToTheOwningGroup(CopyKind kind, CopyMetadata choice)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("secret.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, LinuxXattr.AccessAcl, LinuxXattr.SampleAcl);

        var copy = await CopyWith.Copy(kind, file, root, "copy.txt", choice);

        Assert.Null(LinuxXattr.Get(copy.Path, LinuxXattr.AccessAcl));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(copy.Path));
    }

    [LinuxAttributesTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithoutPermissions_OverAMoreOpenFile_NarrowsItToTheSource(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("secret.txt");
        file.SetText("secret");
        File.SetUnixFileMode(file.Path, OwnerOnly);
        var existing = root.CreateFile("public.txt");
        existing.SetText("public");
        File.SetUnixFileMode(existing.Path, EveryoneReadWrite);

        var copy = await CopyWith.Copy(kind, file, root, "public.txt", CopyMetadata.None, overwrite: true);

        Assert.Equal("secret", File.ReadAllText(copy.Path));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(copy.Path));
    }

    [LinuxAttributesTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
    public async Task Copy_WithoutAChoice_OverAFileWithAList_LeavesItsNamedUsersNoMoreThanTheSourceGives(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("secret.txt");
        file.SetText("secret");
        File.SetUnixFileMode(file.Path, OwnerOnly);
        var existing = root.CreateFile("shared.txt");
        existing.SetText("shared");
        LinuxXattr.Set(existing.Path, LinuxXattr.AccessAcl, LinuxXattr.SampleAcl);

        var copy = await CopyWith.Copy(kind, file, root, "shared.txt", metadata: null, overwrite: true);

        // The group bits are the mask of the list that stayed: nothing passes it.
        Assert.Equal("secret", File.ReadAllText(copy.Path));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(copy.Path));
    }

    // === The access control list ===

    [LinuxAttributesTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithAccessControl_CarriesTheList(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("shared.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, LinuxXattr.AccessAcl, LinuxXattr.SampleAcl);

        var copy = await CopyWith.Copy(kind, file, root, "copy.txt", CopyMetadata.AccessControl);

        Assert.Equal("data", File.ReadAllText(copy.Path));
        Assert.Equal(LinuxXattr.SampleAcl, LinuxXattr.Get(copy.Path, LinuxXattr.AccessAcl));
        Assert.Equal(ModeWithSampleAcl, File.GetUnixFileMode(copy.Path));
    }

    [LinuxAttributesTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
    public async Task Copy_WithAccessControl_OfAFileWithoutAList_OverOneThatHasIt_RemovesIt(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("plain.txt");
        file.SetText("new");
        File.SetUnixFileMode(file.Path, OwnerOnly);
        var existing = root.CreateFile("shared.txt");
        existing.SetText("old");
        LinuxXattr.Set(existing.Path, LinuxXattr.AccessAcl, LinuxXattr.SampleAcl);

        var copy = await CopyWith.Copy(kind, file, root, "shared.txt", CopyMetadata.AccessControl, overwrite: true);

        Assert.Equal("new", File.ReadAllText(copy.Path));
        Assert.Null(LinuxXattr.Get(copy.Path, LinuxXattr.AccessAcl));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(copy.Path));
    }

    // === A choice the destination cannot hold ===

    [LinuxAttributesTheory(needsSmallerLimitInTempFolder: true)]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_OfAnAttributeTheDestinationCannotHold_Fails_AndLeavesNoCopy(CopyKind kind)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(other).CreateFile("source.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, "user.filehub.large", new byte[LinuxXattr.LargeValue]);
        var root = NewRoot(temp);

        var thrown = await Assert.ThrowsAsync<FileHubException>(
            () => CopyWith.Copy(kind, file, root, "copy.txt", CopyMetadata.ExtendedAttributes));

        Assert.IsNotType<FileAlreadyExistsException>(thrown);
        Assert.False(File.Exists(Path.Combine(temp.Path, "copy.txt")));
        Assert.Equal("data", File.ReadAllText(file.Path));
    }

    [LinuxAttributesTheory(needsSmallerLimitInTempFolder: true)]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Move_OfAnAttributeTheDestinationCannotHold_Fails_AndKeepsTheSource(CopyKind kind)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(other).CreateFile("source.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, "user.filehub.large", new byte[LinuxXattr.LargeValue]);
        var root = NewRoot(temp);

        await Assert.ThrowsAsync<FileHubException>(
            () => CopyWith.Move(kind, file, root, "moved.txt", CopyMetadata.ExtendedAttributes));

        Assert.False(File.Exists(Path.Combine(temp.Path, "moved.txt")));
        Assert.Equal("data", File.ReadAllText(file.Path));
    }

    // Unchosen, the attributes are not carried, so the limit does not matter.
    [LinuxAttributesTheory(needsSmallerLimitInTempFolder: true)]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithoutAChoice_OfAFileWithAnAttributeTheDestinationCannotHold_Succeeds(CopyKind kind)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(other).CreateFile("source.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, "user.filehub.large", new byte[LinuxXattr.LargeValue]);

        var copy = await CopyWith.Copy(kind, file, NewRoot(temp), "copy.txt", metadata: null);

        Assert.Equal("data", File.ReadAllText(copy.Path));
    }

    // === Directories and moves ===

    [LinuxAttributesTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryCopy_UsesTheHubsChoice(bool async)
    {
        using var temp = new TempDirectory();
        var root = new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.All }).Root;
        var directory = root.CreateDirectory("source");
        var file = directory.CreateDirectory("inner").CreateFile("a.txt");
        file.SetText("data");
        LinuxXattr.Set(file.Path, Note, "kept"u8.ToArray());
        LinuxXattr.Set(file.Path, LinuxXattr.AccessAcl, LinuxXattr.SampleAcl);

        var copy = async ? await directory.CopyToAsync(root, "copy") : directory.CopyTo(root, "copy");

        var copied = Path.Combine(copy.Path, "inner", "a.txt");
        Assert.Equal("data", File.ReadAllText(copied));
        Assert.Equal("kept"u8.ToArray(), LinuxXattr.Get(copied, Note));
        Assert.Equal(LinuxXattr.SampleAcl, LinuxXattr.Get(copied, LinuxXattr.AccessAcl));
    }

    [LinuxAttributesTheory(needsSecondVolume: true)]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Move_ToAnotherFileSystem_WithAll_CarriesEverything(CopyKind kind)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewRoot(temp).CreateFile("source.txt");
        file.SetText("data");
        var sourcePath = file.Path;
        LinuxXattr.Set(sourcePath, Note, "kept"u8.ToArray());
        LinuxXattr.Set(sourcePath, LinuxXattr.AccessAcl, LinuxXattr.SampleAcl);
        File.SetLastWriteTimeUtc(sourcePath, Written);

        var moved = await CopyWith.Move(kind, file, NewRoot(other), "moved.txt", CopyMetadata.All);

        Assert.False(File.Exists(sourcePath));
        Assert.Equal("data", File.ReadAllText(moved.Path));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(moved.Path));
        Assert.Equal("kept"u8.ToArray(), LinuxXattr.Get(moved.Path, Note));
        Assert.Equal(LinuxXattr.SampleAcl, LinuxXattr.Get(moved.Path, LinuxXattr.AccessAcl));
        Assert.Equal(ModeWithSampleAcl, File.GetUnixFileMode(moved.Path));
    }
#endif
}
