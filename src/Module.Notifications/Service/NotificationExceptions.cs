namespace VeloTime.Module.Notifications.Service;

/// <summary>A failure the API maps to a ProblemDetails response with a stable <c>code</c>.</summary>
public sealed class NotificationException(int statusCode, string code) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}

/// <summary>Field-level validation failures, returned as a ValidationProblem.</summary>
public sealed class NotificationValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("Notification validation failed.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}
