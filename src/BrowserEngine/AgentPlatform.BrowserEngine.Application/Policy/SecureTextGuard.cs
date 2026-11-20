// File: SecureTextGuard.cs
// The pure decisions of secure text (build-browser-engine part 2; BE-C19, BE-C20, threat model 7.3 steps 3 and 4 and 7.4):
//   * ISecureTextHostGate is the ONE seam that says which hosts a secure value may be typed into. The interim implementation is the connection's own start host (exactly one
//     host, IDN-normalised, compared exactly). When build-connection-wizard's credential-scope host list (ICredentialHostPolicy / ICredentialHostListReader) lands on master, the
//     adoption is ONE adapter implementing this interface over that policy: its ICredentialHostPolicy.EvaluateAsync(CredentialHostQuery) is asynchronous and takes tenant, target type
//     ("Browser"), scope and host, and it fails closed on an empty or unavailable list, so this seam is asynchronous too and takes exactly those values; nothing else in the engine
//     changes, and the BE-C19 tests are re-run against it.
//   * SecureTextGuard.Decide turns the facts the browser adapter read at the moment of typing (top-level URL, frame origins, the element's own origin, the element kind) into
//     either null (allowed) or a stable refusal code. No I/O.

using AgentPlatform.BrowserEngine.Domain;

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>Decides whether a secure value may be typed into a page of a host.</summary>
public interface ISecureTextHostGate
{
    /// <summary>Tells whether the host is on the allowed list for this call.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="connectionId">The pinned connection.</param>
    /// <param name="scopeName">The credential scope the tool pins.</param>
    /// <param name="normalisedHost">The page's host, lower-case ASCII, trailing dot removed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when allowed; false (and on any doubt, including an unavailable list) refuses.</returns>
    Task<bool> IsAllowedAsync(Guid tenantId, Guid connectionId, string scopeName, string normalisedHost, CancellationToken cancellationToken);
}

/// <summary>The interim allowed-host source: exactly the connection revision's start host (threat model 7.4).</summary>
public sealed class ConnectionStartHostGate : ISecureTextHostGate
{
    private readonly string _startHost;

    /// <summary>Creates the gate over a start host.</summary>
    /// <param name="startHost">The normalised start host of the active revision.</param>
    public ConnectionStartHostGate(string startHost) => _startHost = startHost;

    /// <inheritdoc/>
    public Task<bool> IsAllowedAsync(Guid tenantId, Guid connectionId, string scopeName, string normalisedHost, CancellationToken cancellationToken) =>
        Task.FromResult(!string.IsNullOrEmpty(_startHost) && string.Equals(_startHost, normalisedHost, StringComparison.Ordinal));
}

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

/// <summary>The pure secure-text decision.</summary>
public static class SecureTextGuard
{
    /// <summary>Decides one typing.</summary>
    /// <param name="facts">The page facts.</param>
    /// <param name="field">username or password.</param>
    /// <param name="hostAllowed">The allowed-host decision for a normalised host.</param>
    /// <param name="allowPlainHttp">Whether http is acceptable (Development and Test).</param>
    /// <param name="host">The normalised top-level host, or "none" when it could not be read.</param>
    /// <returns>Null when allowed, else SECURE_TEXT_HOST_NOT_ALLOWED, SECURE_TEXT_FRAME_NOT_ALLOWED or SECURE_TEXT_TARGET_NOT_ALLOWED.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The top-level URL must parse, be https (http only when allowed) and have a host the gate allows (BE-C19; host through the shared URL normaliser, BE-C08).
    /// 2. Every frame origin up to the main frame and the element's own origin must equal the main frame's origin; an opaque origin ("null"), about:blank, srcdoc, blob: or data: never does.
    /// 3. The element must be an input of type password for the password field, or a text-like input for the username field; contenteditable, textarea, select, hidden, disabled or read-only are refused (BE-C20).
    /// </remarks>
    public static string? Decide(SecureTextPageFacts facts, string field, Func<string, bool> hostAllowed, bool allowPlainHttp, out string host)
    {
        host = "none";
        if (!BrowserUrlNormaliser.TryNormaliseUrl(facts.TopUrl, out var top) || top.Host.Kind != HostKind.Name)
        {
            return BrowserErrorCodes.SecureTextHostNotAllowed;
        }

        host = top.Host.Text;
        var secure = string.Equals(top.Scheme, "https", StringComparison.Ordinal) || (allowPlainHttp && string.Equals(top.Scheme, "http", StringComparison.Ordinal));
        if (!secure || !hostAllowed(top.Host.Text))
        {
            return BrowserErrorCodes.SecureTextHostNotAllowed;
        }

        var mainOrigin = OriginOf(top);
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
