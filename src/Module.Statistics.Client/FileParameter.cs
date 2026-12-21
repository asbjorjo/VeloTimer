namespace VeloTime.Module.Statistics.Client;

/// <summary>
/// A file part of a multipart request (<see cref="IStatisticsClient.UploadOwnDeviceRecordingAsync(Guid, FileParameter)"/>).
/// NSwag references this type for the <c>IFormFile</c> schema ASP.NET Core emits but does not generate it, so it is
/// declared here with NSwag's usual shape.
/// </summary>
public sealed class FileParameter(Stream data, string? fileName = null, string? contentType = null)
{
    public Stream Data { get; } = data;
    public string? FileName { get; } = fileName;
    public string? ContentType { get; } = contentType;
}
