// File: ImportUrlRule.cs
// The rules for a spec "import by URL" (connection-wizard.md section 5.4, control W16): the URL the Runner may fetch, and the content types it may accept.
//   * absolute, https (http only where the base URL policy tolerates it: Development and Test), no userinfo, no fragment, at most 2,048 characters, no whitespace or control character;
//   * the port is on the platform's allowed ports, the host is not a private or reserved IP literal and is on the platform outbound allow-list (the same BaseUrlPolicy a base URL uses);
//   * SIGNED or credentialed links are refused (IMPORT_URL_SIGNED): a query name that is a signature or token marker (X-Amz-Signature, X-Amz-Credential, sig, signature, token,
//     code ...), a secret-like query name, a secret-shaped value, or a secret-shaped PATH segment (pre-signed path styles, WA-F07). The text of the refusal never echoes the URL.
// The same check runs at the Platform API (fast feedback) and again in the Runner (authoritative). No credential is ever attached to an import fetch.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Manifests;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>Validates the URL and the response content type of an import by URL.</summary>
public static class ImportUrlRule
{
    /// <summary>The refusal code for a link that carries a signature, token or other credential.</summary>
    public const string SignedCode = "IMPORT_URL_SIGNED";

    /// <summary>The refusal code for a URL that is malformed or not allowed by the outbound rules.</summary>
    public const string InvalidCode = "IMPORT_URL_INVALID";

    /// <summary>The refusal code for a document that is larger than the import limit.</summary>
    public const string TooLargeCode = "IMPORT_TOO_LARGE";

    /// <summary>The refusal code for a response whose content type is not an accepted document type.</summary>
    public const string ContentTypeCode = "IMPORT_CONTENT_TYPE";

    /// <summary>The refusal code for any redirect (never followed).</summary>
    public const string RedirectCode = "REDIRECT_NOT_FOLLOWED";

    /// <summary>The longest URL.</summary>
    public const int MaxLength = 2048;

    /// <summary>The fixed plain-language message of a signed-link refusal.</summary>
    public const string SignedMessage = "Signed or credentialed links are not accepted; upload the file instead.";

    private static readonly HashSet<string> SignedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "x-amz-signature", "x-amz-credential", "x-amz-security-token", "x-goog-signature", "x-goog-credential", "sig", "sv", "se", "sp", "sr", "signature", "token", "code",
        "access_token", "id_token", "refresh_token", "apikey", "api_key", "key", "auth", "authorization", "password", "secret",
    };

    private static readonly HashSet<string> AllowedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/json", "application/yaml", "application/x-yaml", "text/yaml", "text/x-yaml", "application/vnd.oai.openapi", "application/vnd.oai.openapi+json", "text/plain",
    };

    /// <summary>Checks an import URL.</summary>
    /// <param name="url">The submitted URL.</param>
    /// <param name="policy">The platform base URL policy (scheme tolerance, ports, host allow-list).</param>
    /// <returns>Null when acceptable; otherwise the stable code and a fixed message (never the input).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Length, whitespace and control characters; absolute URI; scheme; no userinfo; no fragment.
    /// 2. Signed-link markers and secret-like content in the query (IMPORT_URL_SIGNED).
    /// 3. Port, private literal and host allow-list through the same checks a base URL uses.
    /// </remarks>
    public static (string Code, string Message)? Check(string? url, BaseUrlPolicy policy)
    {
        const string invalid = "The URL must be an absolute https link to a public host that is on this platform's allow-list.";
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxLength || url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return (InvalidCode, invalid);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || url.Contains('@') || url.Contains('#') || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0)
        {
            return (InvalidCode, invalid);
        }

        if (!(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && policy.AllowInsecureHttp)))
        {
            return (InvalidCode, invalid);
        }

        if (IsSigned(uri))
        {
            return (SignedCode, SignedMessage);
        }

        if (!policy.AllowedPorts.Contains(uri.Port))
        {
            return (InvalidCode, invalid);
        }

        var host = uri.Host.Trim('[', ']');
        if (System.Net.IPAddress.TryParse(host, out var address) && BaseUrlRule.IsPrivateOrReserved(address))
        {
            return (InvalidCode, invalid);
        }

        return policy.IsHostAllowed(uri.Host) ? null : (InvalidCode, invalid);
    }

    /// <summary>True when the media type is one the importer accepts (parameters such as charset are ignored).</summary>
    /// <param name="mediaType">The response media type, or null.</param>
    /// <returns>True for the allow-listed document types.</returns>
    public static bool IsAllowedContentType(string? mediaType) => mediaType is not null && AllowedContentTypes.Contains(mediaType.Trim());

    /// <summary>The host of a URL for audit and logs (host and port only, never path or query), or null when the text is not a URL.</summary>
    /// <param name="url">The URL text.</param>
    /// <returns>host or host:port, or null.</returns>
    public static string? HostOnly(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? (uri.IsDefaultPort ? uri.IdnHost : uri.IdnHost + ":" + uri.Port)
            : null;

    /// <summary>True when the query carries a signature or token marker, a secret-like name, or a secret-shaped value, or when a PATH segment is secret-shaped (WA-F07: pre-signed path styles).</summary>
    /// <param name="uri">The parsed URL.</param>
    /// <returns>True when the link looks signed or credentialed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Every path segment is URL-decoded and scanned with the platform's secret-like content rule as a value (JWTs, cloud access keys, connection-string passwords and the like).
    /// 2. The query names are checked against the signature markers and the secret-like name rule; the query values are scanned as values.
    /// </remarks>
    private static bool IsSigned(Uri uri)
    {
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Unescape).ToList();
        if (segments.Count > 0 && SecretLikeContent.FindPaths(JsonSerializer.Serialize(segments)).Count > 0)
        {
            return true;
        }

        var query = uri.Query.TrimStart('?');
        if (query.Length == 0)
        {
            return false;
        }

        var values = new List<string>();
        foreach (var pair in query.Split('&'))
        {
            var eq = pair.IndexOf('=');
            var name = Unescape(eq < 0 ? pair : pair[..eq]);
            var value = eq < 0 ? string.Empty : Unescape(pair[(eq + 1)..]);
            if (SignedNames.Contains(name))
            {
                return true;
            }

            if (SecretLikeContent.FindPaths("{" + JsonSerializer.Serialize(name) + ":\"x\"}").Count > 0)
            {
                return true;
            }

            values.Add(value);
        }

        return SecretLikeContent.FindPaths(new StringBuilder().Append(JsonSerializer.Serialize(values)).ToString()).Count > 0;
    }

    /// <summary>URL-decodes a segment or query part; text that is not valid percent-encoding is returned unchanged.</summary>
    /// <param name="text">The raw part.</param>
    /// <returns>The decoded text.</returns>
    private static string Unescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return text;
        }
    }
}
