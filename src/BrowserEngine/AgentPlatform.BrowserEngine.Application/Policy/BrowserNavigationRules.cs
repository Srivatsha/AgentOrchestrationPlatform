// File: BrowserNavigationRules.cs
// Scheme and destination rules for navigation (BE-C12, threat T7). Two moments:
//   * BEFORE the browser is asked to go anywhere (open_browser.url, navigate_to_url.url): the target must be an absolute http(s) URL with no userinfo, on an
//     outbound-allowed host, using https (http only in Development and Test). file:, data:, chrome:, view-source:, javascript:, ftp: and ws: targets are refused here
//     and the browser is never called.
//   * AFTER every navigation, back, forward, refresh and popup creation: the page URL must be about:blank or an http(s) URL on an outbound-allowed host. Anything else
//     (a page that ended on a refused host, a data: or file: document) closes the page and fails the step OUTBOUND_BLOCKED.
// Pure and offline.

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>Navigation scheme and destination checks.</summary>
public static class BrowserNavigationRules
{
    /// <summary>Checks a navigation target before the browser is called.</summary>
    /// <param name="url">The target URL.</param>
    /// <param name="policy">The session's egress policy.</param>
    /// <returns>True when the browser may be asked to load it.</returns>
    public static bool IsAcceptableTarget(string? url, BrowserEgressPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.DecideUrl(url).Allowed;
    }

    /// <summary>Checks the URL a page ended on after an action.</summary>
    /// <param name="pageUrl">The page URL as the browser reports it.</param>
    /// <param name="policy">The session's egress policy.</param>
    /// <returns>True for exactly about:blank, or an http(s) URL on an outbound-allowed host.</returns>
    public static bool IsAcceptablePageUrl(string? pageUrl, BrowserEgressPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (string.Equals(pageUrl, "about:blank", StringComparison.Ordinal))
        {
            return true;
        }

        return policy.DecideUrl(pageUrl).Allowed;
    }
}
