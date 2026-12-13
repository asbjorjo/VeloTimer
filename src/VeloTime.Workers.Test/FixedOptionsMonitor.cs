using Microsoft.Extensions.Options;

namespace VeloTime.Workers.Test;

/// <summary>An options monitor over one instance, which a test may change between steps.</summary>
internal sealed class FixedOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
