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
    /// 4. Any other net:: error is NAVIGATION_FAILED; a lost browser (see <see cref="IndicatesLostBrowser"/>) is BROWSER_SESSION_LOST; anything else is ACTION_FAILED.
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

        if (IndicatesLostBrowser(exception, text))
        {
            return BrowserErrorCodes.SessionLost;
        }

        return BrowserErrorCodes.ActionFailed;
    }

    /// <summary>The fixed phrases Playwright and its driver use when the browser process, the driver connection, the page or the target is gone. Read only here; never returned or logged.</summary>
    private static readonly string[] LostBrowserPhrases =
    {
        "Target page, context or browser has been closed",
        "has been closed",
        "Target closed",
        "Target crashed",
        "Page crashed",
        "Browser closed",
        "Browser has disconnected",
        "Connection closed",
        "Connection disposed",
        "Browser process exited",
        "Driver process exited",
    };

    /// <summary>Tells whether an exception means the browser, its driver connection, the page or the target is gone (a crash, a process exit or a disconnect).</summary>
    /// <param name="exception">The exception.</param>
    /// <param name="text">The exception's message (read here only).</param>
    /// <returns>True for a lost browser.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A disposed object (the driver or the context was torn down) is a lost browser; so is a Playwright target-closed exception type.
    /// 2. A broken pipe to the driver (an IOException naming the pipe) is a lost browser.
    /// 3. Otherwise the message is matched against the fixed phrases the driver uses.
    /// </remarks>
    internal static bool IndicatesLostBrowser(Exception exception, string text)
    {
        if (exception is ObjectDisposedException || exception.GetType().Name == "TargetClosedException")
        {
            return true;
        }

        if (exception is System.IO.IOException && text.Contains("pipe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var phrase in LostBrowserPhrases)
        {
            if (text.Contains(phrase, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
