// File: TelemetryLabelGuard.cs
// Keeps metric labels (and span names) bounded (security control T7). A metric label is a time series: a label
// whose value a caller can choose (a model string, an exception message, an id) lets one tenant create unbounded
// series, which costs the operator money and can take the metrics backend down. This guard sits between the
// LLM span emitter and PlatformTelemetry.RecordLlmCall: a model or provider value is admitted only when it has the
// shape of a catalog id AND the number of distinct values seen has not reached a small cap; anything else becomes
// the constant "unknown". Outcomes are mapped through a closed set. One guard instance lives for one host (the
// emitter owns it), so its cap is per process, not shared between tests.
// A guard cannot know the real catalog (that lives in the LLM Gateway); the Gateway already resolves the model
// from the routing entry and overwrites any caller-supplied model, and this guard is the second, independent
// line: even a routing entry or provider response carrying an odd string cannot grow the series count past the cap.

using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using AgentPlatform.Observability.Application.Services;

namespace AgentPlatform.Observability.Application.Telemetry;

/// <summary>Bounds the values of metric labels so their cardinality cannot be chosen by a caller.</summary>
public sealed partial class TelemetryLabelGuard
{
    /// <summary>The constant used for any value that is refused.</summary>
    public const string Unknown = "unknown";

    /// <summary>The most distinct model ids admitted as a metric label by one guard.</summary>
    public const int MaxModels = 64;

    /// <summary>The most distinct provider ids admitted as a metric label by one guard.</summary>
    public const int MaxProviders = 16;

    private static readonly HashSet<string> Outcomes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ok", "error", "succeeded", "completed", "failed", "cancelled", "approved", "rejected", "escalated", "expired", "timed_out",
    };

    private static readonly DefaultRedactionFilter Redaction = new();

    private readonly ConcurrentDictionary<string, byte> _models = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _providers = new(StringComparer.Ordinal);

    /// <summary>The compiled pattern a model or provider id must match: letters, digits and . _ : / - only, at most 64 characters.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/>.</returns>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/\-]{0,63}$")]
    private static partial Regex IdShape();

    /// <summary>
    /// Returns the label value to use for a model id.
    /// </summary>
    /// <param name="model">The model id reported for the call.</param>
    /// <returns>The model id when it is id-shaped and within the cap; otherwise <see cref="Unknown"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse null, empty and anything that is not catalog-id shaped (no spaces, quotes, secrets, long text).
    /// 2. Admit a value already seen; admit a new value only while fewer than <see cref="MaxModels"/> are known.
    /// 3. Otherwise return "unknown".
    /// </remarks>
    public string Model(string? model) => Admit(model, _models, MaxModels);

    /// <summary>Returns the label value to use for a provider id, under the same rules as <see cref="Model"/> with a smaller cap.</summary>
    /// <param name="provider">The provider id reported for the call.</param>
    /// <returns>The provider id, or <see cref="Unknown"/>.</returns>
    public string Provider(string? provider) => Admit(provider, _providers, MaxProviders);

    /// <summary>
    /// Returns an id for a span attribute: shape-checked but not capped (an attribute is not a time series).
    /// </summary>
    /// <param name="value">The id.</param>
    /// <returns>The id when id-shaped, otherwise <see cref="Unknown"/>.</returns>
    public static string Attribute(string? value) => value is not null && IdShape().IsMatch(value) && Redaction.Redact(value) == value ? value : Unknown;

    /// <summary>
    /// Maps an outcome onto the closed set of outcome names.
    /// </summary>
    /// <param name="outcome">An outcome name from the caller.</param>
    /// <returns>The outcome when it is in the closed set, otherwise "other". Exception text can never become a label.</returns>
    public static string Outcome(string? outcome) => outcome is not null && Outcomes.Contains(outcome) ? outcome : "other";

    /// <summary>
    /// Admits an id as a metric label value under a fixed cap, so a label can never carry a secret or grow without bound.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Reject null, non id-shaped values, and any value the redaction filter would change (it looks like a secret): return Unknown.
    /// 2. Return a value already admitted.
    /// 3. Return Unknown once the known set reached the cap (it can overshoot by the number of racing threads at most).
    /// 4. Otherwise remember the value and return it.
    /// </remarks>
    private static string Admit(string? value, ConcurrentDictionary<string, byte> known, int cap)
    {
        // A value the redaction filter would change looks like a secret (an api key, a card number): never a label.
        if (value is null || !IdShape().IsMatch(value) || Redaction.Redact(value) != value)
        {
            return Unknown;
        }

        if (known.ContainsKey(value))
        {
            return value;
        }

        // Count can overshoot the cap by the number of racing threads at most; the bound stays small and fixed.
        if (known.Count >= cap)
        {
            return Unknown;
        }

        known.TryAdd(value, 0);
        return value;
    }
}
