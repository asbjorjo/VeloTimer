using System.IO.Compression;
using System.Security.Cryptography;

namespace VeloTime.Module.Statistics.Service.DeviceData;

/// <summary>How an uploaded device file read.</summary>
public enum DeviceUploadStatus
{
    /// <summary>A FIT activity with records: <see cref="DeviceUpload.File"/> and <see cref="DeviceUpload.ContentHash"/> are set.</summary>
    Read,
    /// <summary>Not a FIT activity with records, nor a ZIP holding exactly one.</summary>
    Unreadable,
    /// <summary>The FIT file inside a ZIP is over <see cref="DeviceUploadReader.MaxFileBytes"/>.</summary>
    TooLarge,
}

/// <summary>An uploaded device file, read.</summary>
/// <param name="ContentHash">Lowercase hex SHA-256 of the FIT file (of the ZIP's <c>.fit</c> entry for a ZIP).</param>
public sealed record DeviceUpload(DeviceUploadStatus Status, string? ContentHash, DeviceFile? File);

/// <summary>
/// Reads an uploaded device file (api/device-recording-contract.md "Upload"): a FIT file, or a ZIP holding exactly one
/// <c>.fit</c> entry (an "original" export from a device platform comes zipped). A ZIP is recognised by its magic bytes,
/// not its name; its entry is decompressed counting the bytes read, never trusting the declared length. At most
/// <see cref="MaxConcurrentReads"/> files are read at once per process; further uploads wait for a turn.
/// </summary>
public static class DeviceUploadReader
{
    /// <summary>The largest file accepted, uploaded or decompressed from a ZIP (10 MB).</summary>
    public const long MaxFileBytes = 10 * 1024 * 1024;
    /// <summary>Files read at once per process.</summary>
    public const int MaxConcurrentReads = 2;
    /// <summary>Entries in a ZIP looked at: more is not a device export.</summary>
    private const int MaxZipEntries = 64;

    private static readonly SemaphoreSlim Reads = new(MaxConcurrentReads, MaxConcurrentReads);

    /// <summary>Reads <paramref name="content"/>, waiting for a turn among <see cref="MaxConcurrentReads"/>.</summary>
    public static async Task<DeviceUpload> ReadAsync(byte[] content, CancellationToken cancellationToken)
    {
        await Reads.WaitAsync(cancellationToken);
        try
        {
            return Read(content, cancellationToken);
        }
        finally
        {
            Reads.Release();
        }
    }

    private static DeviceUpload Read(byte[] content, CancellationToken cancellationToken)
    {
        var fit = content;
        if (IsZip(content))
        {
            var (status, entry) = Unzip(content, cancellationToken);
            if (status != DeviceUploadStatus.Read) return new(status, null, null);
            fit = entry!;
        }
        if (DeviceFitReader.Read(fit, cancellationToken) is not { } file) return new(DeviceUploadStatus.Unreadable, null, null);
        return new(DeviceUploadStatus.Read, Convert.ToHexStringLower(SHA256.HashData(fit)), file);
    }

    /// <summary>A local file header (<c>PK\x03\x04</c>) or an empty archive's end record (<c>PK\x05\x06</c>).</summary>
    public static bool IsZip(ReadOnlySpan<byte> content) =>
        content.Length >= 4 && content[0] == 'P' && content[1] == 'K'
        && ((content[2] == 3 && content[3] == 4) || (content[2] == 5 && content[3] == 6));

    private static (DeviceUploadStatus Status, byte[]? Fit) Unzip(byte[] content, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxZipEntries) return (DeviceUploadStatus.Unreadable, null);
            var fits = archive.Entries
                .Where(e => e.Name.Length > 0 && e.Name.EndsWith(".fit", StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToList();
            if (fits.Count != 1) return (DeviceUploadStatus.Unreadable, null);

            using var entry = fits[0].Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = entry.Read(chunk, 0, chunk.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (buffer.Length + read > MaxFileBytes) return (DeviceUploadStatus.TooLarge, null);
                buffer.Write(chunk, 0, read);
            }
            return (DeviceUploadStatus.Read, buffer.ToArray());
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or IOException
                                              or ArgumentException)
        {
            // Corrupt, encrypted or an unsupported compression method.
            return (DeviceUploadStatus.Unreadable, null);
        }
    }
}
