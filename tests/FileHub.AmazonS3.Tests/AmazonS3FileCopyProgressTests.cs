using FileHub.AmazonS3.Tests.Fakes;
using FileHub.Memory;

namespace FileHub.AmazonS3.Tests;

/// <summary>
/// What a progress sink sees when a single file is copied or moved by the S3
/// driver: one report at the end when S3 makes the copy, and reports that
/// follow the bytes when the content goes to another driver. Runs against the
/// in-memory S3 fake.
/// </summary>
public class AmazonS3FileCopyProgressTests
{
    private const int FileLength = 200_000;

    // More than three of the 1 MiB blocks a streamed copy reads at a time.
    private const int StreamedLength = 3 * 1024 * 1024 + 17;

    private static (AmazonS3FileHub Hub, InMemoryS3Client Client) NewHub()
    {
        var client = new InMemoryS3Client(bucket: "b", region: "us-east-1");
        return (AmazonS3FileHub.FromS3Client(client), client);
    }

    private static FileEntry NewFile(DirectoryEntry root, int length = FileLength)
    {
        root.CreateFile("source.bin").SetBytes(new byte[length]);
        return root.OpenFile("source.bin");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_InsideTheBucket_ReportsOnce_WhenTheObjectIsDone(bool async)
    {
        var (hub, client) = NewHub();
        var source = NewFile(hub.Root);
        var destination = hub.Root.CreateDirectory("destination");
        var copiesBefore = client.CopyInvocationCount;
        var progress = new RecordingProgress();

        var copy = async
            ? await source.CopyToAsync(destination, "copy.bin", progress)
            : source.CopyTo(destination, "copy.bin", progress);

        Assert.Equal(1, client.CopyInvocationCount - copiesBefore);
        var report = Assert.Single(progress.Reports);
        Assert.Equal(FileLength, report.BytesTransferred);
        Assert.Equal(FileLength, report.TotalBytes);
        Assert.Equal(FileLength, copy.ReadAllBytes().Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_InsideTheBucket_ReportsOnce_WhenTheCopyIsDone(bool async)
    {
        var (hub, _) = NewHub();
        var source = NewFile(hub.Root);
        var destination = hub.Root.CreateDirectory("destination");
        var progress = new RecordingProgress();

        var moved = async
            ? await source.MoveToAsync(destination, "moved.bin", progress)
            : source.MoveTo(destination, "moved.bin", progress);

        var report = Assert.Single(progress.Reports);
        Assert.Equal(FileLength, report.BytesTransferred);
        Assert.Equal(FileLength, report.TotalBytes);
        Assert.Equal(FileLength, moved.ReadAllBytes().Length);
        Assert.False(hub.Root.Exists("source.bin"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_ToAnotherDriver_ReportsAsTheBytesGo(bool async)
    {
        var (hub, client) = NewHub();
        var source = NewFile(hub.Root, StreamedLength);
        var memory = new MemoryFileHub();
        var copiesBefore = client.CopyInvocationCount;
        var progress = new RecordingProgress();

        var copy = async
            ? await source.CopyToAsync(memory.Root, "copy.bin", progress)
            : source.CopyTo(memory.Root, "copy.bin", progress);

        Assert.Equal(0, client.CopyInvocationCount - copiesBefore);
        var reports = progress.Reports;
        Assert.True(reports.Count > 1, $"expected reports along the way, got {reports.Count}");
        long previous = 0;
        foreach (var report in reports)
        {
            Assert.Equal(StreamedLength, report.TotalBytes);
            Assert.True(report.BytesTransferred > previous, $"a report went back or repeated: {report.BytesTransferred} after {previous}");
            previous = report.BytesTransferred;
        }
        Assert.Equal(StreamedLength, reports[^1].BytesTransferred);
        Assert.Equal(StreamedLength, copy.ReadAllBytes().Length);
    }
}
