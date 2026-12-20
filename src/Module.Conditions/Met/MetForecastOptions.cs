namespace VeloTime.Module.Conditions.Met;

/// <summary>Configuration section <c>Conditions:Met</c>.</summary>
public sealed class MetForecastOptions
{
    public const string Section = "Conditions:Met";

    /// <summary>Fetch forecasts at all. Tests and local runs without network turn it off.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// The contact MET's terms require in the User-Agent: an email address or a website. Without one nothing is fetched.
    /// Set in deployment configuration, never in the repository.
    /// </summary>
    public string? Contact { get; set; }
    /// <summary>How often the worker looks for due facilities.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(10);
    /// <summary>The shortest time between two fetches for one facility, whatever <c>Expires</c> says.</summary>
    public TimeSpan MinimumRefresh { get; set; } = TimeSpan.FromMinutes(55);
    /// <summary>A random delay of up to this is added to each next fetch, spreading requests over the hour.</summary>
    public TimeSpan Jitter { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>The wait after a failed fetch.</summary>
    public TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromMinutes(15);
}
