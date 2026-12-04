namespace VeloTime.Module.Displays.Service;

/// <summary>A failure the API maps to a ProblemDetails response with a stable <c>code</c> and optional extensions.</summary>
public sealed class DisplayException(int statusCode, string code, IReadOnlyDictionary<string, object?>? extensions = null)
    : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, object?> Extensions { get; } = extensions ?? new Dictionary<string, object?>();
}

/// <summary>Field-level validation failures, returned as a ValidationProblem.</summary>
public sealed class DisplayValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("Display validation failed.")
{
    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}
