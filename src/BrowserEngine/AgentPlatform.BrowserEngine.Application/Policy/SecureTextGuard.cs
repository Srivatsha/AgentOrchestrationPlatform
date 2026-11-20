// File: SecureTextGuard.cs
// The pure decisions of secure text (build-browser-engine part 2; BE-C19, BE-C20, threat model 7.3 steps 3 and 4 and 7.4), restated for build-destination-simplification
// (owner decision 2026-11-20, fixed protection D4). There is NO host list and no gate seam any more (ISecureTextHostGate and its interim start-host gate are removed):
//   * SecureTextOrigin.TryFromStartUrl derives the ONE origin a secret may be typed on: scheme, host and port of the browser connection Active revision's start URL (the
//     destination a second person approved). It is a fixed rule in code, with no setting;
//   * SecureTextGuard.Decide turns the facts the browser adapter read at the moment of typing (top-level URL, frame origins, the element's own origin, the element kind) into
//     either null (allowed) or a stable refusal code: the top-level origin must be https (http only in Development and Test) and equal the approved origin (asked through a
//     callback, so the runtime can also re-check that the revision is still active), every frame up to the main frame and the element's document must share that origin, and
//     the element must be the right kind of field. No I/O.

using AgentPlatform.BrowserEngine.Domain;

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>What the adapter read from the page at the moment of typing.</summary>
/// <param name="TopUrl">The top-level page URL.</param>
/// <param name="FrameOrigins">The origin of each frame from the element's frame up to the main frame (element's first); an unparsable one is "null".</param>
/// <param name="ElementOrigin">The element document's own self.origin ("null" for an opaque origin).</param>
/// <param name="Tag">Lower-case tag name.</param>
/// <param name="InputType">Lower-case input type, or empty.</param>
/// <param name="Editable">True for contenteditable.</param>
/// <param name="Disabled">True when disabled or read-only.</param>
/// <param name="Hidden">True when type hidden or not rendered.</param>
public sealed record SecureTextPageFacts(string TopUrl, IReadOnlyList<string> FrameOrigins, string ElementOrigin, string Tag, string InputType, bool Editable, bool Disabled, bool Hidden);

/// <summary>The approved origin of a browser connection revision (fixed protection D4).</summary>
public static class SecureTextOrigin
{
    /// <summary>Derives the origin a secure value may be typed on from the Active revision's start URL.</summary>
    /// <param name="startUrl">The revision's start URL.</param>
    /// <param name="origin">The origin text (scheme://host[:port], the default port omitted), or empty when refused.</param>
    /// <returns>True when the start URL normalises (BE-C08) to an http or https URL whose host is a name; false otherwise (nothing can be typed on such a connection).</returns>
    public static bool TryFromStartUrl(string? startUrl, out string origin)
    {
        origin = string.Empty;
        if (!BrowserUrlNormaliser.TryNormaliseUrl(startUrl, out var url) || url.Host.Kind != HostKind.Name || url.Scheme is not ("https" or "http"))
        {
            return false;
        }

        origin = SecureTextGuard.OriginOf(url);
        return true;
    }
}

/// <summary>The pure secure-text decision.</summary>
public static class SecureTextGuard
{
    /// <summary>Decides one typing.</summary>
    /// <param name="facts">The page facts.</param>
    /// <param name="field">username or password.</param>
    /// <param name="originAllowed">The approved-origin decision for the top-level page origin (scheme://host[:port]).</param>
    /// <param name="allowPlainHttp">Whether http is acceptable (Development and Test).</param>
    /// <param name="host">The normalised top-level host, or "none" when it could not be read.</param>
    /// <returns>Null when allowed, else SECURE_TEXT_HOST_NOT_ALLOWED, SECURE_TEXT_FRAME_NOT_ALLOWED or SECURE_TEXT_TARGET_NOT_ALLOWED.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The top-level URL must parse, have a name host, be https (http only when allowed) and have exactly the approved origin (BE-C19, D4; host through the shared URL normaliser, BE-C08).
    /// 2. Every frame origin up to the main frame and the element's own origin must equal the main frame's origin; an opaque origin ("null"), about:blank, srcdoc, blob: or data: never does.
    /// 3. The element must be an input of type password for the password field, or a text-like input for the username field; contenteditable, textarea, select, hidden, disabled or read-only are refused (BE-C20).
    /// </remarks>
    public static string? Decide(SecureTextPageFacts facts, string field, Func<string, bool> originAllowed, bool allowPlainHttp, out string host)
    {
        host = "none";
        if (!BrowserUrlNormaliser.TryNormaliseUrl(facts.TopUrl, out var top) || top.Host.Kind != HostKind.Name)
        {
            return BrowserErrorCodes.SecureTextHostNotAllowed;
        }

        host = top.Host.Text;
        var mainOrigin = OriginOf(top);
        var secure = string.Equals(top.Scheme, "https", StringComparison.Ordinal) || (allowPlainHttp && string.Equals(top.Scheme, "http", StringComparison.Ordinal));
        if (!secure || !originAllowed(mainOrigin))
        {
            return BrowserErrorCodes.SecureTextHostNotAllowed;
        }

        if (facts.FrameOrigins.Count == 0 || facts.FrameOrigins.Any(o => !string.Equals(o, mainOrigin, StringComparison.Ordinal)) || !string.Equals(facts.ElementOrigin, mainOrigin, StringComparison.Ordinal))
        {
            return BrowserErrorCodes.SecureTextFrameNotAllowed;
        }

        if (facts.Editable || facts.Disabled || facts.Hidden || facts.Tag != "input")
        {
            return BrowserErrorCodes.SecureTextTargetNotAllowed;
        }

        var ok = string.Equals(field, "password", StringComparison.Ordinal)
            ? facts.InputType == "password"
            : facts.InputType is "" or "text" or "email" or "tel";
        return ok ? null : BrowserErrorCodes.SecureTextTargetNotAllowed;
    }

    /// <summary>Builds the origin text a browser reports for a normalised URL: scheme, host and port (the default port omitted).</summary>
    /// <param name="url">The normalised URL.</param>
    /// <returns>The origin, for example https://allowed.test or http://allowed.test:7801.</returns>
    public static string OriginOf(NormalisedUrl url) =>
        (url.Scheme == "https" && url.Port == 443) || (url.Scheme == "http" && url.Port == 80) ? $"{url.Scheme}://{url.Host.Text}" : $"{url.Scheme}://{url.Host.Text}:{url.Port}";
}
