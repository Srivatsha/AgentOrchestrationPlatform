// File: BrowserErrorMapper.cs
// Maps every Playwright and driver exception to a stable code and fixed text (BE-C25). The exception's own text (the call log, the selector, the URL, the page text) is
// read ONLY here, inside the engine, to tell a strict-mode violation from a timeout; it is never returned, never logged and never wrapped as an inner exception. Callers
// log the exception TYPE and the code only. A navigation error that happens while the egress proxy refused something is OUTBOUND_BLOCKED, because the browser sees a
// refused tunnel or a closed connection and cannot tell a policy refusal from a network error.

using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>Maps exceptions to fixed codes.</summary>
public static class BrowserErrorMapper
{
    /// <summary>Maps one exception.</summary>
    /// <param name="exception">The exception from a Playwright call.</param>
    /// <param name="refusalsDuringCommand">True when the egress proxy or the route layer refused any request while the command ran.</param>
    /// <param name="elementMissing">True when the command's target matched no element when checked after the failure, or null when not checked.</param>
    /// <returns>A stable code from <see cref="BrowserErrorCodes"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A policy refusal during the command wins for navigation-type failures (net:: errors) and timeouts: OUTBOUND_BLOCKED.
    /// 2. A strict-mode violation is TARGET_NOT_UNIQUE.
    /// 3. A timeout is ELEMENT_NOT_FOUND when the target is missing, else ACTION_TIMEOUT.
    /// 4. Any other net:: error is NAVIGATION_FAILED; a closed page, context or driver is BROWSER_SESSION_LOST; anything else is ACTION_FAILED.
    /// </remarks>
    public static string Map(Exception exception, bool refusalsDuringCommand, bool? elementMissing = null)
    {
        var text = exception.Message ?? string.Empty;
        var isNet = text.Contains("net::ERR_", StringComparison.Ordinal);
        if (refusalsDuringCommand && (isNet || exception is TimeoutException))
        {
            return BrowserErrorCodes.OutboundBlocked;
        }

        if (text.Contains("strict mode violation", StringComparison.OrdinalIgnoreCase))
        {
            return BrowserErrorCodes.TargetNotUnique;
        }

        if (exception is TimeoutException || text.Contains("Timeout", StringComparison.Ordinal) && text.Contains("exceeded", StringComparison.Ordinal))
        {
            return elementMissing == true ? BrowserErrorCodes.ElementNotFound : BrowserErrorCodes.ActionTimeout;
        }

        if (isNet)
        {
            return BrowserErrorCodes.NavigationFailed;
        }

        if (text.Contains("Target page, context or browser has been closed", StringComparison.Ordinal)
            || text.Contains("has been closed", StringComparison.Ordinal)
            || text.Contains("Target closed", StringComparison.Ordinal)
            || exception is ObjectDisposedException)
        {
            return BrowserErrorCodes.SessionLost;
        }

        return BrowserErrorCodes.ActionFailed;
    }
}
