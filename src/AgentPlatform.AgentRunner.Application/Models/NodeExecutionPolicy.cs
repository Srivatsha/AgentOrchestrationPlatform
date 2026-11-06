// File: NodeExecutionPolicy.cs
// The optional per-node retry/timeout policy (MaxAttempts, BackoffSeconds, TimeoutSeconds) any
// action node may carry in its Properties. Pure parsing + validation with no DTF types so it is
// unit-testable; WorkflowOrchestration applies it using durable timers (never Task.Delay).
//
// All three keys are optional. With none set the policy is "no retry, no timeout", which is
// byte-for-byte the pre-existing behaviour - a graph authored before this feature existed replays
// and runs identically.

using System.Globalization;

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>Retry and timeout settings for one node execution.</summary>
/// <param name="MaxAttempts">Total attempts including the first (1 = no retry).</param>
/// <param name="BackoffSeconds">Base delay before the first retry; doubles on each further retry, capped at <see cref="MaxBackoffSeconds"/>.</param>
/// <param name="TimeoutSeconds">Per-attempt wall-clock limit; 0 means no limit.</param>
public sealed record NodeExecutionPolicy(int MaxAttempts, int BackoffSeconds, int TimeoutSeconds)
{
    /// <summary>Property key for the total attempt count.</summary>
    public const string MaxAttemptsKey = "MaxAttempts";

    /// <summary>Property key for the base retry delay.</summary>
    public const string BackoffSecondsKey = "BackoffSeconds";

    /// <summary>Property key for the per-attempt timeout.</summary>
    public const string TimeoutSecondsKey = "TimeoutSeconds";

    /// <summary>Hard ceiling on attempts - a retry storm against a real downstream is a bigger risk than a too-low cap.</summary>
    public const int MaxAttemptsCeiling = 10;

    /// <summary>Hard ceiling on the delay between two attempts (also the exponential-backoff cap).</summary>
    public const int MaxBackoffSeconds = 3600;

    /// <summary>Hard ceiling on a per-attempt timeout (24h).</summary>
    public const int MaxTimeoutSeconds = 86400;

    /// <summary>The policy that changes nothing: one attempt, no timeout.</summary>
    public static NodeExecutionPolicy None { get; } = new(1, 0, 0);

    /// <summary>True when this policy would alter how the node runs at all.</summary>
    public bool IsActive => MaxAttempts > 1 || TimeoutSeconds > 0;

    /// <summary>The delay before retry number <paramref name="retryNumber"/> (1 = the first retry): base * 2^(n-1), capped.</summary>
    /// <param name="retryNumber">1-based retry ordinal.</param>
    public TimeSpan GetDelayBeforeRetry(int retryNumber)
    {
        if (BackoffSeconds <= 0)
        {
            return TimeSpan.Zero;
        }

        var seconds = (double)BackoffSeconds * Math.Pow(2, Math.Max(0, retryNumber - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, MaxBackoffSeconds));
    }

    /// <summary>
    /// Reads the policy from a node's properties.
    /// </summary>
    /// <param name="properties">The node's property bag.</param>
    /// <returns>The parsed policy, or <see cref="None"/> when no key is present.</returns>
    /// <exception cref="InvalidOperationException">A present key is not an integer within its allowed range - surfaced to the author as a Validation failure rather than silently ignored, since a typo'd retry count would otherwise quietly mean "never retry".</exception>
    public static NodeExecutionPolicy FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        var maxAttempts = ReadInt(properties, MaxAttemptsKey, defaultValue: 1, min: 1, max: MaxAttemptsCeiling);
        var backoff = ReadInt(properties, BackoffSecondsKey, defaultValue: maxAttempts > 1 ? 5 : 0, min: 0, max: MaxBackoffSeconds);
        var timeout = ReadInt(properties, TimeoutSecondsKey, defaultValue: 0, min: 0, max: MaxTimeoutSeconds);
        return new NodeExecutionPolicy(maxAttempts, backoff, timeout);
    }

    /// <summary>Reads an integer policy setting, failing with the key named, because a mistyped retry setting should stop the node rather than silently disable retries.</summary>
    private static int ReadInt(IReadOnlyDictionary<string, string> properties, string key, int defaultValue, int min, int max)
    {
        if (!properties.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return defaultValue;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        {
            throw new InvalidOperationException($"Property '{key}' must be an integer between {min} and {max}, but was '{raw}'.");
        }

        return value;
    }
}
