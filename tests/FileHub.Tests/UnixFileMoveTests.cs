using System.Runtime.Versioning;
using FileHub.Local;

namespace FileHub.Tests;

/// <summary>
/// <see cref="UnixFileMove"/> on its own: a move inside one file system, and
/// the answer it gives when the two paths are on different ones.
/// </summary>
[UnsupportedOSPlatform("windows")]
public class UnixFileMoveTests
{
    [UnixOnlyFact]
    public void Move_WithinAFileSystem_Renames()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(temp.Path, "b.txt");
        File.WriteAllText(source, "data");

        var outcome = UnixFileMove.Move(source, destination, overwrite: false);

        Assert.Equal(UnixFileMove.Outcome.Moved, outcome);
        Assert.False(File.Exists(source));
        Assert.Equal("data", File.ReadAllText(destination));
    }

    [UnixOnlyFact]
    public void Move_KeepsThePermissionBits()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(temp.Path, "b.txt");
        File.WriteAllText(source, "data");
        File.SetUnixFileMode(source, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        UnixFileMove.Move(source, destination, overwrite: false);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(destination));
    }

    [UnixOnlyFact]
    public void Move_WithoutOverwrite_OntoAnExistingFile_Throws_AndKeepsBoth()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(temp.Path, "b.txt");
        File.WriteAllText(source, "new");
        File.WriteAllText(destination, "kept");

        Assert.Throws<IOException>(() => UnixFileMove.Move(source, destination, overwrite: false));

        Assert.Equal("new", File.ReadAllText(source));
        Assert.Equal("kept", File.ReadAllText(destination));
    }

    [UnixOnlyFact]
    public void Move_WithOverwrite_ReplacesTheDestination()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(temp.Path, "b.txt");
        File.WriteAllText(source, "new");
        File.WriteAllText(destination, "old");

        var outcome = UnixFileMove.Move(source, destination, overwrite: true);

        Assert.Equal(UnixFileMove.Outcome.Moved, outcome);
        Assert.False(File.Exists(source));
        Assert.Equal("new", File.ReadAllText(destination));
    }

    [UnixOnlyTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Move_OfAMissingSource_ThrowsFileNotFound(bool overwrite)
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "missing.txt");
        var destination = Path.Combine(temp.Path, "b.txt");

        var thrown = Assert.Throws<FileNotFoundException>(() => UnixFileMove.Move(source, destination, overwrite));

        Assert.Equal(source, thrown.FileName);
        Assert.False(File.Exists(destination));
    }

    [UnixOnlyFact]
    public void Move_OfANameThatIsNotAscii_Renames()
    {
        using var temp = new TempDirectory();
        var source = Path.Combine(temp.Path, "relatório ação.txt");
        var destination = Path.Combine(temp.Path, "résumé 文件.txt");
        File.WriteAllText(source, "data");

        UnixFileMove.Move(source, destination, overwrite: false);

        Assert.False(File.Exists(source));
        Assert.Equal("data", File.ReadAllText(destination));
    }

    [SecondVolumeTheory(TestPlatform.Unix)]
    [InlineData(false)]
    [InlineData(true)]
    public void Move_AcrossFileSystems_AnswersCrossDevice_AndChangesNothing(bool overwrite)
    {
        using var temp = new TempDirectory();
        using var other = SecondVolume.CreateDirectory();
        var source = Path.Combine(temp.Path, "a.txt");
        var destination = Path.Combine(other.Path, "b.txt");
        File.WriteAllText(source, "data");

        var outcome = UnixFileMove.Move(source, destination, overwrite);

        Assert.Equal(UnixFileMove.Outcome.CrossDevice, outcome);
        Assert.Equal("data", File.ReadAllText(source));
        Assert.False(File.Exists(destination));
    }
}
