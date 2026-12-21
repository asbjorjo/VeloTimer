using System.IO.Compression;
using System.Security.Cryptography;
using VeloTime.Module.Statistics.Service.DeviceData;

namespace VeloTime.Module.Statistics.Test;

/// <summary>Reading an uploaded device file: a FIT file or a ZIP holding exactly one (api/device-recording-contract.md "Upload").</summary>
public sealed class DeviceUploadReaderTests
{
    private static readonly DateTime Start = new(2026, 12, 20, 18, 0, 0, DateTimeKind.Utc);

    internal static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var entry = archive.CreateEntry(name, CompressionLevel.SmallestSize).Open();
                entry.Write(content);
            }
        return stream.ToArray();
    }

    [Fact]
    public async Task Reads_a_FIT_file_and_hashes_it()
    {
        var fit = DeviceFitReaderTests.Fit(Start, 60);

        var upload = await DeviceUploadReader.ReadAsync(fit, CancellationToken.None);

        Assert.Equal(DeviceUploadStatus.Read, upload.Status);
        Assert.Equal(60, upload.File!.Records.Count);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(fit)), upload.ContentHash);
    }

    [Fact]
    public async Task Reads_the_FIT_file_in_a_ZIP_and_hashes_the_FIT_file()
    {
        var fit = DeviceFitReaderTests.Fit(Start, 60);

        var upload = await DeviceUploadReader.ReadAsync(Zip(("123456789_ACTIVITY.FIT", fit)), CancellationToken.None);

        Assert.Equal(DeviceUploadStatus.Read, upload.Status);
        Assert.Equal("Garmin Fenix 8", upload.File!.DeviceName);
        Assert.Equal(60, upload.File.Records.Count);
        // The same recording zipped or not is the same file.
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(fit)), upload.ContentHash);
    }

    [Fact]
    public async Task Rejects_a_ZIP_with_several_FIT_files_or_none()
    {
        var fit = DeviceFitReaderTests.Fit(Start, 60);

        Assert.Equal(DeviceUploadStatus.Unreadable,
            (await DeviceUploadReader.ReadAsync(Zip(("a.fit", fit), ("b.fit", fit)), CancellationToken.None)).Status);
        Assert.Equal(DeviceUploadStatus.Unreadable,
            (await DeviceUploadReader.ReadAsync(Zip(("ride.gpx", fit)), CancellationToken.None)).Status);
        Assert.Equal(DeviceUploadStatus.Unreadable, (await DeviceUploadReader.ReadAsync(Zip(), CancellationToken.None)).Status);
        Assert.Equal(DeviceUploadStatus.Unreadable,
            (await DeviceUploadReader.ReadAsync(Zip(("ride.fit", "not a FIT file"u8.ToArray())), CancellationToken.None)).Status);
        var corrupt = Zip(("ride.fit", fit));
        Assert.Equal(DeviceUploadStatus.Unreadable,
            (await DeviceUploadReader.ReadAsync(corrupt[..(corrupt.Length / 2)], CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Stops_decompressing_over_the_limit()
    {
        // 11 MB of zeros compresses to a few kB.
        var bomb = Zip(("ride.fit", new byte[DeviceUploadReader.MaxFileBytes + 1024 * 1024]));
        Assert.True(bomb.Length < 100 * 1024);

        var upload = await DeviceUploadReader.ReadAsync(bomb, CancellationToken.None);

        Assert.Equal(DeviceUploadStatus.TooLarge, upload.Status);
        Assert.Null(upload.File);
    }

    [Fact]
    public async Task Detects_a_ZIP_by_its_content_not_its_name()
    {
        Assert.True(DeviceUploadReader.IsZip(Zip(("ride.fit", [1, 2, 3]))));
        Assert.True(DeviceUploadReader.IsZip(Zip()));
        Assert.False(DeviceUploadReader.IsZip(DeviceFitReaderTests.Fit(Start, 5)));
        Assert.False(DeviceUploadReader.IsZip("PK"u8));
        Assert.Equal(DeviceUploadStatus.Unreadable, (await DeviceUploadReader.ReadAsync("PK\x03\x04 not a zip"u8.ToArray(), CancellationToken.None)).Status);
    }
}
