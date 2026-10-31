using System.Text;
using FileHub.Local;

namespace FileHub.Tests;

/// <summary>
/// Regressions reported by a consumer (youtube-downloader) using two distinct
/// <see cref="LocalFileHub"/> instances: copying between hubs, deleting a
/// non-empty directory without <c>recursive</c>, and writing from a stream
/// without options or progress.
/// </summary>
public class LocalCrossHubTests
{
    [Fact]
    public async Task CopyToAsync_FileToAnotherLocalHub_CopiesContent()
    {
        using var srcTemp = new TempDirectory();
        using var dstTemp = new TempDirectory();
        var source = new LocalFileHub(srcTemp.Path);
        var destination = new LocalFileHub(dstTemp.Path);

        var tempDir = await source.Root.CreateDirectoryAsync("downloads-temp");
        var file = await tempDir.CreateFileAsync("video.mp4");
        await file.SetTextAsync("payload");

        var copied = await file.CopyToAsync(destination.Root, "video.mp4");

        Assert.Equal("payload", await copied.ReadAllTextAsync());
        Assert.True(File.Exists(Path.Combine(dstTemp.Path, "video.mp4")));
        Assert.True(await file.ExistsAsync());
    }

    [Fact]
    public async Task CopyToAsync_FileToSubdirectoryOfAnotherLocalHub_CopiesContent()
    {
        using var srcTemp = new TempDirectory();
        using var dstTemp = new TempDirectory();
        var source = new LocalFileHub(srcTemp.Path);
        var destination = new LocalFileHub(dstTemp.Path);

        var file = await source.Root.CreateFileAsync("a.txt");
        await file.SetTextAsync("abc");
        var target = await destination.Root.CreateDirectoryAsync("chosen");

        var copied = await file.CopyToAsync(target, "a.txt");

        Assert.Equal("abc", await copied.ReadAllTextAsync());
        Assert.True(File.Exists(Path.Combine(dstTemp.Path, "chosen", "a.txt")));
    }

    [Fact]
    public void CopyTo_FileToAnotherLocalHub_CopiesContent()
    {
        using var srcTemp = new TempDirectory();
        using var dstTemp = new TempDirectory();
        var source = new LocalFileHub(srcTemp.Path);
        var destination = new LocalFileHub(dstTemp.Path);

        var file = source.Root.CreateFile("a.txt");
        file.SetText("abc");

        var copied = file.CopyTo(destination.Root, "a.txt");

        Assert.Equal("abc", copied.ReadAllText());
    }

    [Fact]
    public async Task MoveToAsync_FileToAnotherLocalHub_MovesContent()
    {
        using var srcTemp = new TempDirectory();
        using var dstTemp = new TempDirectory();
        var source = new LocalFileHub(srcTemp.Path);
        var destination = new LocalFileHub(dstTemp.Path);

        var file = await source.Root.CreateFileAsync("a.txt");
        await file.SetTextAsync("abc");

        var moved = await file.MoveToAsync(destination.Root, "a.txt");

        Assert.Equal("abc", await moved.ReadAllTextAsync());
        Assert.False(File.Exists(Path.Combine(srcTemp.Path, "a.txt")));
    }

    [Fact]
    public async Task CopyToAsync_DirectoryToAnotherLocalHub_CopiesTree()
    {
        using var srcTemp = new TempDirectory();
        using var dstTemp = new TempDirectory();
        var source = new LocalFileHub(srcTemp.Path);
        var destination = new LocalFileHub(dstTemp.Path);

        var dir = await source.Root.CreateDirectoryAsync("job");
        var file = await dir.CreateFileAsync("inner/a.txt");
        await file.SetTextAsync("abc");

        await dir.CopyToAsync(destination.Root, "job");

        Assert.Equal("abc", File.ReadAllText(Path.Combine(dstTemp.Path, "job", "inner", "a.txt")));
    }

    [Fact]
    public async Task DeleteAsync_NonEmptyDirectoryWithoutRecursive_Throws()
    {
        using var temp = new TempDirectory();
        var hub = new LocalFileHub(temp.Path);
        var dir = await hub.Root.CreateDirectoryAsync("job");
        await dir.CreateFileAsync("a.txt");

        await Assert.ThrowsAsync<DirectoryNotEmptyException>(() => dir.DeleteAsync());
        await Assert.ThrowsAsync<DirectoryNotEmptyException>(() => hub.Root.DeleteAsync("job"));
        Assert.True(Directory.Exists(Path.Combine(temp.Path, "job")));
    }

    [Fact]
    public async Task DeleteIfExistsAsync_NonEmptyDirectory_ThrowsInsteadOfSilentlyKeepingIt()
    {
        using var temp = new TempDirectory();
        var hub = new LocalFileHub(temp.Path);
        var dir = await hub.Root.CreateDirectoryAsync("job");
        await dir.CreateFileAsync("a.txt");

        await Assert.ThrowsAsync<DirectoryNotEmptyException>(() => hub.Root.DeleteIfExistsAsync("job"));
        Assert.Throws<DirectoryNotEmptyException>(() => hub.Root.DeleteIfExists("job"));
    }

    [Fact]
    public async Task CopyFromStreamAsync_WithoutOptionsAndProgress_Writes()
    {
        using var temp = new TempDirectory();
        var hub = new LocalFileHub(temp.Path);
        var file = await hub.Root.CreateFileAsync("a.txt");

        using var input = new MemoryStream(Encoding.UTF8.GetBytes("abc"));
        await file.CopyFromStreamAsync(input);

        Assert.Equal("abc", await file.ReadAllTextAsync());
    }
}
