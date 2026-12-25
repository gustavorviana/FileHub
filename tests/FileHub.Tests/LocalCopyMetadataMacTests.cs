using System.Diagnostics;
using FileHub.Local;
using CopyKind = FileHub.Tests.LocalCopyTraitsTests.CopyKind;

namespace FileHub.Tests;

/// <summary>
/// What a Local copy carries on macOS when the caller chooses: the extended
/// attributes and the access control list, each only when named. The
/// netstandard2.0 build refuses a choice of metadata outside Windows, so
/// these run on the net8.0 build.
/// </summary>
public class LocalCopyMetadataMacTests
{
#if !FILEHUB_NETSTANDARD
    private const string TestAttribute = "com.filehub.test";

    private static DirectoryEntry NewRoot(TempDirectory temp) => new LocalFileHub(temp.Path).Root;

    [MacOnlyTheory]
    [InlineData(CopyKind.Sync, CopyMetadata.ExtendedAttributes, true)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.ExtendedAttributes, true)]
    [InlineData(CopyKind.Sync, CopyMetadata.All, true)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.All, true)]
    [InlineData(CopyKind.Sync, CopyMetadata.Timestamps | CopyMetadata.Permissions, false)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.Timestamps | CopyMetadata.Permissions, false)]
    [InlineData(CopyKind.Sync, CopyMetadata.AccessControl, false)]
    public async Task Copy_CarriesTheExtendedAttributes_OnlyWhenChosen(CopyKind kind, CopyMetadata choice, bool carried)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("download.txt");
        file.SetText("data");
        Run("/usr/bin/xattr", "-w", TestAttribute, "kept", file.Path);

        var copy = await CopyWith.Copy(kind, file, root, "copy.txt", choice);

        Assert.Equal("data", File.ReadAllText(copy.Path));
        Assert.Equal(carried, Run("/usr/bin/xattr", copy.Path).Contains(TestAttribute));
    }

    [MacOnlyTheory]
    [InlineData(CopyKind.Sync, CopyMetadata.AccessControl, true)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.AccessControl, true)]
    [InlineData(CopyKind.Sync, CopyMetadata.All, true)]
    [InlineData(CopyKind.Sync, CopyMetadata.Timestamps | CopyMetadata.Permissions, false)]
    [InlineData(CopyKind.AsyncWithProgress, CopyMetadata.ExtendedAttributes, false)]
    public async Task Copy_CarriesTheAccessControlList_OnlyWhenChosen(CopyKind kind, CopyMetadata choice, bool carried)
    {
        using var temp = new TempDirectory();
        var root = NewRoot(temp);
        var file = root.CreateFile("shared.txt");
        file.SetText("data");
        Run("/bin/chmod", "+a", "everyone allow read", file.Path);

        var copy = await CopyWith.Copy(kind, file, root, "copy.txt", choice);

        Assert.Equal("data", File.ReadAllText(copy.Path));
        Assert.Equal(carried, Run("/bin/ls", "-le", copy.Path).Contains("everyone allow read"));
    }

    // The system's own tools read and write what .NET has no API for.
    private static string Run(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{tool} {string.Join(' ', arguments)}: {error}");
        return output.TrimEnd('\n');
    }
#endif
}
