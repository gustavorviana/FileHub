using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FileHub.Local;
using CopyKind = FileHub.Tests.LocalCopyTraitsTests.CopyKind;

namespace FileHub.Tests;

/// <summary>
/// What a Local copy carries on Windows when the caller chooses: the last
/// write time, the read-only, hidden and system attributes, the alternate
/// data streams and the access control entries set on the file itself.
/// </summary>
[SupportedOSPlatform("windows")]
public class LocalCopyMetadataWindowsTests
{
    private static readonly DateTime Written = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);

    // Accounts that no temp folder grants anything to, so an entry for one of
    // them can only have come from the test.
    private static SecurityIdentifier Guests => new(WellKnownSidType.BuiltinGuestsSid, null);
    private static SecurityIdentifier Anonymous => new(WellKnownSidType.AnonymousSid, null);
    private static SecurityIdentifier NetworkService => new(WellKnownSidType.NetworkServiceSid, null);

    private static DirectoryEntry NewRoot(TempDirectory temp) => new LocalFileHub(temp.Path).Root;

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
            CopyMetadata.Permissions | CopyMetadata.AccessControl,
            CopyMetadata.ExtendedAttributes | CopyMetadata.AccessControl,
            CopyMetadata.Timestamps | CopyMetadata.Permissions | CopyMetadata.ExtendedAttributes,
            CopyMetadata.All,
        };

        foreach (var choice in choices)
            foreach (var kind in Enum.GetValues<CopyKind>())
                yield return new object[] { choice, kind };
    }

    // A file that has one of everything a copy can carry.
    private static FileEntry NewFileWithEverything(DirectoryEntry directory, string name)
    {
        var file = directory.CreateFile(name);
        file.SetText("data");
        File.WriteAllText(file.Path + ":note", "stream");
        Grant(file.Path, Guests);
        File.SetLastWriteTimeUtc(file.Path, Written);
        File.SetAttributes(file.Path, FileAttributes.ReadOnly | FileAttributes.Hidden);
        return file;
    }

    private static void AssertCarriesExactly(CopyMetadata choice, string path)
    {
        Assert.Equal("data", File.ReadAllText(path));

        var writeTime = File.GetLastWriteTimeUtc(path);
        if (choice.HasFlag(CopyMetadata.Timestamps))
            Assert.Equal(Written, writeTime);
        else
            Assert.True(writeTime > Written.AddYears(1), $"write time carried: {writeTime:O}");

        var attributes = File.GetAttributes(path);
        Assert.Equal(choice.HasFlag(CopyMetadata.Permissions), attributes.HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(choice.HasFlag(CopyMetadata.Permissions), attributes.HasFlag(FileAttributes.Hidden));

        Assert.Equal(choice.HasFlag(CopyMetadata.ExtendedAttributes) ? "stream" : null, ReadStream(path, "note"));

        Assert.Equal(choice.HasFlag(CopyMetadata.AccessControl), OwnEntries(path).Contains(Guests));
    }

    [WindowsOnlyTheory]
    [MemberData(nameof(ChoicesAndKinds))]
    public async Task Copy_CarriesExactlyWhatWasChosen(CopyMetadata choice, CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFileWithEverything(root, "source.txt");

        try
        {
            var copy = await CopyWith.Copy(kind, file, root.CreateDirectory("dst"), "copy.txt", choice);

            AssertCarriesExactly(choice, copy.Path);
            // The source is as it was.
            AssertCarriesExactly(CopyMetadata.All, file.Path);
        }
        finally
        {
            ClearAttributes(temp);
        }
    }

    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithoutAChoice_CarriesWhatWindowsOwnCopyCarries(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = NewFileWithEverything(root, "source.txt");

        try
        {
            var copy = await CopyWith.Copy(kind, file, root.CreateDirectory("dst"), "copy.txt", metadata: null);

            AssertCarriesExactly(CopyMetadata.Timestamps | CopyMetadata.Permissions | CopyMetadata.ExtendedAttributes, copy.Path);
        }
        finally
        {
            ClearAttributes(temp);
        }
    }

    // A file's list is its own entries plus the ones its folder hands down.
    // The copy takes the first kind from the source and the second from the
    // folder it lands in.
    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_WithAccessControl_CarriesTheFilesOwnEntries_AndInheritsFromItsNewFolder(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var sourceFolder = root.CreateDirectory("source");
        GrantToFilesInside(sourceFolder.Path, Anonymous);
        var file = sourceFolder.CreateFile("a.txt");
        file.SetText("data");
        Grant(file.Path, Guests);
        var destinationFolder = root.CreateDirectory("destination");
        GrantToFilesInside(destinationFolder.Path, NetworkService);

        var copy = await CopyWith.Copy(kind, file, destinationFolder, "a.txt", CopyMetadata.AccessControl);

        Assert.Equal(new[] { Guests }, OwnEntries(copy.Path));
        var inherited = InheritedEntries(copy.Path);
        Assert.Contains(NetworkService, inherited);
        Assert.DoesNotContain(Anonymous, inherited);
    }

    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
    public async Task Copy_WithAccessControl_OfAFileThatRefusesInheritance_RefusesItToo(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("data");
        var info = new FileInfo(file.Path);
        var security = info.GetAccessControl();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: true);
        info.SetAccessControl(security);
        var expected = OwnEntries(file.Path);
        var destinationFolder = root.CreateDirectory("destination");
        GrantToFilesInside(destinationFolder.Path, NetworkService);

        var copy = await CopyWith.Copy(kind, file, destinationFolder, "a.txt", CopyMetadata.AccessControl);

        Assert.True(new FileInfo(copy.Path).GetAccessControl().AreAccessRulesProtected);
        Assert.Equal(expected, OwnEntries(copy.Path));
        Assert.Empty(InheritedEntries(copy.Path));
    }

    [WindowsOnlyTheory]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.Async)]
    public async Task Copy_WithAccessControl_OverAFileWithItsOwnEntries_FromAFileWithNone_LeavesNone(CopyKind kind)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("a.txt");
        file.SetText("new");
        var existing = root.CreateFile("b.txt");
        existing.SetText("old");
        Grant(existing.Path, Guests);

        var copy = await CopyWith.Copy(kind, file, root, "b.txt", CopyMetadata.AccessControl, overwrite: true);

        // With the list chosen, the copy has the source's own entries: none.
        Assert.Equal("new", File.ReadAllText(copy.Path));
        Assert.Empty(OwnEntries(copy.Path));
    }

    [WindowsOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectoryCopy_UsesTheHubsChoice(bool async)
    {
        using var temp = new TempDirectory();
        var root = new LocalFileHub(temp.Path, new LocalHubOptions { CopyMetadata = CopyMetadata.All }).Root;
        var directory = root.CreateDirectory("source");
        NewFileWithEverything(directory, "a.txt");

        try
        {
            var copy = async ? await directory.CopyToAsync(root, "copy") : directory.CopyTo(root, "copy");

            AssertCarriesExactly(CopyMetadata.All, Path.Combine(copy.Path, "a.txt"));
        }
        finally
        {
            ClearAttributes(temp);
        }
    }

    // Across volumes the move has to copy, so the choice applies to it.
    public static IEnumerable<object[]> MoveChoicesAndKinds()
    {
        var choices = new[]
        {
            CopyMetadata.None,
            CopyMetadata.Permissions,
            CopyMetadata.Timestamps | CopyMetadata.Permissions | CopyMetadata.ExtendedAttributes,
            CopyMetadata.All,
        };

        foreach (var choice in choices)
            foreach (var kind in Enum.GetValues<CopyKind>())
                yield return new object[] { choice, kind };
    }

    [SecondVolumeTheory(TestPlatform.Windows)]
    [MemberData(nameof(MoveChoicesAndKinds))]
    public async Task Move_AcrossVolumes_CarriesExactlyWhatWasChosen(CopyMetadata choice, CopyKind kind)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewFileWithEverything(NewRoot(temp), "source.txt");
        var sourcePath = file.Path;

        try
        {
            var moved = await CopyWith.Move(kind, file, NewRoot(other), "moved.txt", choice);

            Assert.False(File.Exists(sourcePath));
            AssertCarriesExactly(choice, moved.Path);
        }
        finally
        {
            ClearAttributes(temp);
            ClearAttributes(other);
        }
    }

    [SecondVolumeTheory(TestPlatform.Windows)]
    [InlineData(CopyKind.Sync)]
    [InlineData(CopyKind.SyncWithProgress)]
    [InlineData(CopyKind.Async)]
    [InlineData(CopyKind.AsyncWithProgress)]
    public async Task Copy_AcrossVolumes_WithAll_CarriesEverything(CopyKind kind)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var file = NewFileWithEverything(NewRoot(temp), "source.txt");

        try
        {
            var copy = await CopyWith.Copy(kind, file, NewRoot(other), "copy.txt", CopyMetadata.All);

            AssertCarriesExactly(CopyMetadata.All, copy.Path);
        }
        finally
        {
            ClearAttributes(temp);
            ClearAttributes(other);
        }
    }

    private static void Grant(string path, SecurityIdentifier account)
    {
        var info = new FileInfo(path);
        var security = info.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.Read, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    private static void GrantToFilesInside(string folder, SecurityIdentifier account)
    {
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            account, FileSystemRights.Read, InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    private static SecurityIdentifier[] OwnEntries(string path) => Entries(path, inherited: false);

    private static SecurityIdentifier[] InheritedEntries(string path) => Entries(path, inherited: true);

    private static SecurityIdentifier[] Entries(string path, bool inherited)
        => new FileInfo(path).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.IsInherited == inherited)
            .Select(rule => (SecurityIdentifier)rule.IdentityReference)
            .OrderBy(sid => sid.Value, StringComparer.Ordinal)
            .ToArray();

    private static string? ReadStream(string path, string name)
    {
        try
        {
            return File.ReadAllText(path + ":" + name);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    // A read-only file cannot be deleted on Windows, so the temp directory
    // could not clean up after itself.
    private static void ClearAttributes(TempDirectory temp)
    {
        foreach (var path in Directory.EnumerateFiles(temp.Path, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, FileAttributes.Normal);
    }
}
