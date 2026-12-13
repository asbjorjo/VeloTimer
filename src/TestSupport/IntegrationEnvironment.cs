namespace VeloTime.TestSupport;

/// <summary>
/// Reads the connection variables that turn on integration tests (PostgreSQL, Redis).
/// Locally and in the CI unit job a missing variable means "skip". With
/// <c>VELOTIME_TEST_REQUIRE_INTEGRATION=true</c> (the CI integration job) a missing
/// variable fails the test instead, so an unset or misspelled variable can't turn
/// integration tests into silent skips or early-return passes. See docs/ci-plan.md.
/// </summary>
public static class IntegrationEnvironment
{
    public const string RequireVariable = "VELOTIME_TEST_REQUIRE_INTEGRATION";

    public static bool Required =>
        string.Equals(Environment.GetEnvironmentVariable(RequireVariable), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the variable is unset and integration tests are not required: skip or return early.
    /// When they are required this is always false, and <see cref="Get"/> then fails the test.
    /// </summary>
    public static bool IsMissing(string name) =>
        !Required && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name));

    /// <summary>The variable's value; null when unset, or an exception when integration tests are required.</summary>
    public static string? Get(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(value)) return value;
        if (Required)
            throw new InvalidOperationException(
                $"{name} is not set, but {RequireVariable}=true requires every integration test to run. Set it in the CI integration job.");
        return null;
    }

    /// <summary>The first variable that is set; null when none is, or an exception when integration tests are required.</summary>
    public static string? FirstOf(params string[] names)
    {
        foreach (var name in names)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        if (Required)
            throw new InvalidOperationException(
                $"None of {string.Join(", ", names)} is set, but {RequireVariable}=true requires every integration test to run.");
        return null;
    }
}
