// File: AlwaysKeepErrorsSamplingPolicy.cs
// Default ISamplingPolicy implementation satisfying component-technical-specification.md
// §13's stated requirement: "always keep error traces regardless of sample rate." This is
// the platform's documented sampling policy for this library (see the Definition of Done
// item "Sampling policy defined and documented") - a random/probabilistic sample against
// the configured rate for everything else, but never for a span already marked as an error.

using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;

namespace AgentPlatform.Observability.Application.Services;

/// <summary>
/// Sampling policy: always export a span flagged as an error, regardless of the
/// configured sample rate; otherwise, sample probabilistically at that rate.
/// </summary>
public sealed class AlwaysKeepErrorsSamplingPolicy : ISamplingPolicy
{
    private readonly Random _random;

    /// <summary>
    /// Creates the policy with an injectable random source, so tests can supply a
    /// deterministic one instead of depending on real randomness.
    /// </summary>
    /// <param name="random">The random source to sample with; defaults to <see cref="Random.Shared"/>.</param>
    public AlwaysKeepErrorsSamplingPolicy(Random? random = null)
    {
        _random = random ?? Random.Shared;
    }

    /// <summary>
    /// One sentence: decides whether <paramref name="span"/> should be exported.
    /// </summary>
    /// <param name="span">The candidate span.</param>
    /// <param name="configuredSampleRate">The deployment's configured sample rate in [0.0, 1.0].</param>
    /// <returns>True if the span should be forwarded to exporters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. If the span is flagged as an error, always export it - this is the
    ///    "always keep error traces" requirement and short-circuits the rate check.
    /// 2. Otherwise, treat a configured rate &gt;= 1.0 as "export everything" and
    ///    &lt;= 0.0 as "export nothing," without touching the random source (keeps
    ///    those two boundary cases deterministic even with a shared Random instance).
    /// 3. Otherwise, sample probabilistically: export when a fresh random draw in
    ///    [0.0, 1.0) falls below the configured rate.
    /// </remarks>
    public bool ShouldExport(TelemetrySpanRecord span, double configuredSampleRate)
    {
        if (span.IsError)
        {
            return true;
        }

        if (configuredSampleRate >= 1.0)
        {
            return true;
        }

        if (configuredSampleRate <= 0.0)
        {
            return false;
        }

        return _random.NextDouble() < configuredSampleRate;
    }
}
