// File: RunPayloadCleaner.cs
// The one cleaning chain every run text goes through before it leaves the Gateway, shared by the step
// drawer (RunStepDetailsService) and the Steps tab (RunStepsService) so the two can never drift:
//   1. secret asset values are masked out (IRunSecretMasker),
//   2. web address query strings are removed (RunUrlQueryRemover, an early pass),
//   3. the payload redactor runs (IRunPayloadRedactor),
//   4. query strings are removed again (the required final pass).
// A null result at any stage for a non-empty text means that stage failed: the caller withholds the text
// (fail closed). Cutting to a display size is always done AFTER this chain, never before, so a secret is
// never split by a cut into something no pattern recognises.

using AgentPlatform.WebApiGateway.Application.Interfaces;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The shared mask, redact and strip chain.</summary>
internal static class RunPayloadCleaner
{
    /// <summary>Cleans one text.</summary>
    /// <param name="text">The raw text, or null.</param>
    /// <param name="masker">The run's secret masker.</param>
    /// <param name="redactor">The payload redactor.</param>
    /// <returns>The cleaned text; the input unchanged when it is null or empty; null when a stage failed (withhold).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Nothing to clean for a null or empty text.
    /// 2. Mask secret values; strip query strings once (the redactor's email pattern would otherwise turn "https://user:pass@host/p"
    ///    into "https://user:[REDACTED_EMAIL]/p" and leave the user name behind); redact; strip again.
    /// 3. A null at any stage returns null.
    /// </remarks>
    public static string? Clean(string? text, IRunSecretMasker masker, IRunPayloadRedactor redactor)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var masked = masker.Mask(text);
        var stripped = masked is null ? null : RunUrlQueryRemover.Strip(masked);
        var redacted = stripped is null ? null : redactor.Redact(stripped);
        return redacted is null ? null : RunUrlQueryRemover.Strip(redacted);
    }
}
