// File: DefaultRedactionFilter.cs
// Pure-logic default implementation of IRedactionFilter. Lives in Application/Services
// rather than Infrastructure because it has zero dependency on any concrete SDK or I/O -
// it is a use-case-level rule (redact-before-record), not a wired-up external service,
// consistent with the Project structure convention's guidance that Application/Services
// holds orchestration logic that "depends on Domain + its own Interfaces/ only, never a
// concrete Infrastructure type."

using System.Text.RegularExpressions;
using AgentPlatform.Observability.Application.Interfaces;

namespace AgentPlatform.Observability.Application.Services;

/// <summary>
/// A pattern-based <see cref="IRedactionFilter"/> that strips common secret- and
/// PII-shaped substrings (emails, bearer/API-key-style tokens, credit-card-like digit
/// runs) out of free text, replacing each with a fixed placeholder.
/// </summary>
public sealed partial class DefaultRedactionFilter : IRedactionFilter
{
    /// <summary>One sentence: the compiled pattern matching email-shaped substrings.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}")]
    private static partial Regex EmailPattern();

    /// <summary>One sentence: the compiled pattern matching "key: value"/"token=value"-shaped secret assignments.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"(?i:(bearer|api[_-]?key|secret|password|token)['""]?\s*[:=]\s*['""]?)([A-Za-z0-9\-_\.]{8,})")]
    private static partial Regex SecretAssignmentPattern();

    /// <summary>One sentence: the compiled pattern matching an HTTP "Bearer &lt;token&gt;" credential, where the token follows the word after whitespace and no ':' or '=' (the form an Authorization header value takes).</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"(?i:\b(bearer)\s+)([A-Za-z0-9\-_\.~+/]{8,}=*)")]
    private static partial Regex BearerTokenPattern();

    /// <summary>One sentence: the compiled pattern matching an HTTP "Basic &lt;base64&gt;" credential; to spare prose such as "basic understanding" the token must contain a digit, '+' or '/', or end in '='.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"(?i:\b(basic)\s+)((?=[A-Za-z0-9+/]*[0-9+/]|[A-Za-z0-9+/]{8,}=)[A-Za-z0-9+/]{8,}=*)")]
    private static partial Regex BasicTokenPattern();

    /// <summary>One sentence: the compiled pattern matching a JSON Web Token (two base64url JSON segments, then the signature).</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]+\.eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*")]
    private static partial Regex JwtPattern();

    /// <summary>One sentence: the compiled pattern matching well-known provider API key shapes (sk-..., sk-ant-..., sk-proj-..., Google AIza..., GitHub gh*_, Slack xox*-, AWS AKIA...), whatever text surrounds them.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"\b(?:sk-[A-Za-z0-9_\-]{12,}|AIza[0-9A-Za-z_\-]{20,}|gh[pousr]_[A-Za-z0-9]{20,}|xox[abprs]-[A-Za-z0-9\-]{10,}|AKIA[0-9A-Z]{16})")]
    private static partial Regex ProviderKeyPattern();

    /// <summary>One sentence: the compiled pattern matching a secret-named URL query parameter (token, key, sig, secret, password ...) of any length, so "?token=SECRET" is caught even when the value is short.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"(?i:([?&](?:access_token|token|api[_-]?key|apikey|key|sig|signature|secret|password|code)=))[^&\s""'<>]+")]
    private static partial Regex QuerySecretPattern();

    /// <summary>One sentence: the compiled pattern matching the password in a URL user part (scheme://user:password@host, the user may be empty), group 1 keeping the scheme and user.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    /// <remarks>
    /// Steps: the password runs greedily (any character except whitespace, '"', '&lt;' and '&gt;') up to the LAST '@' of the
    /// whitespace-delimited token, so a password holding '@' or '/' is masked whole. The cost is deliberate over-masking: a later '@'
    /// in the path or query ("?email=a@b.com") pulls the host and path into the masked span. Leaking a password is worse than losing a host.
    /// </remarks>
    [GeneratedRegex(@"(?i)\b([a-z][a-z0-9+.\-]*://[^/\s:@]*:)[^\s""<>]+@")]
    private static partial Regex UrlCredentialPattern();

    /// <summary>One sentence: the compiled pattern matching 13-16 digit, credit-card-shaped digit runs.</summary>
    /// <returns>A cached, source-generated <see cref="Regex"/> instance.</returns>
    [GeneratedRegex(@"\b(?:\d[ -]?){13,16}\b")]
    private static partial Regex CreditCardLikePattern();

    /// <summary>
    /// Applies the email/secret/credit-card patterns above, in order, to
    /// <paramref name="content"/> and returns the result.
    /// </summary>
    /// <param name="content">The raw text to scan. Null or empty returns unchanged.</param>
    /// <returns>The redacted text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return the input unchanged if it's null or empty - nothing to redact.
    /// 2. Replace email-shaped substrings with "[REDACTED_EMAIL]".
    /// 3. Replace "key: value"/"token=value"-shaped assignments, where the key name
    ///    suggests a secret, keeping the key name but replacing the value with
    ///    "[REDACTED_SECRET]" - this avoids over-redacting ordinary prose that
    ///    happens to contain the word "password" without an actual value attached.
    /// 3b. Replace "Bearer &lt;token&gt;" (token after whitespace, 8 or more token characters) with
    ///    "Bearer [REDACTED_SECRET]". Step 3 only matches a ':' or '=' separator, so without this an
    ///    Authorization header value such as "Bearer eyJ..." passed through unredacted.
    /// 2c. Replace provider API key shapes (sk-..., sk-ant-..., sk-proj-..., AIza..., ghp_..., xox*-..., AKIA...) and the
    ///    values of secret-named URL query parameters (?token=..., &amp;key=...) with "[REDACTED_SECRET]" (security control T8).
    /// 2b. Replace JWTs (eyJ...eyJ...sig) with "[REDACTED_SECRET]" before the other secret patterns run.
    /// 3c. Replace "Basic &lt;base64&gt;" with "Basic [REDACTED_SECRET]" (token of 8 or more characters containing a
    ///    digit, '+' or '/', or ending in '='). Step 3 also tolerates a closing quote before the separator, so
    ///    a JSON-shaped "apiKey":"value" is caught even in text that does not parse.
    /// 4. Replace 13-16 digit runs (with optional spaces/dashes, matching common
    ///    credit-card number shapes) with "[REDACTED_NUMBER]".
    /// </remarks>
    public string Redact(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return content;
        }

        // The URL password is masked first so "svc:pw@host.example.com" is not read as an email address.
        var withoutUrlPasswords = UrlCredentialPattern().Replace(content, "$1[REDACTED_SECRET]@");
        return RedactSecrets(EmailPattern().Replace(withoutUrlPasswords, "[REDACTED_EMAIL]"));
    }

    /// <summary>
    /// Applies only the secret and card-number patterns (everything in <see cref="Redact"/> except the email step).
    /// Used by <see cref="SecretsOnlyRedactionFilter"/> for queue item data, where email addresses are kept.
    /// </summary>
    /// <param name="content">The raw text to scan. Null or empty returns unchanged.</param>
    /// <returns>The text with secrets replaced.</returns>
    /// <remarks>Steps: run the JWT, provider key, URL secret, assignment, bearer, basic and card patterns in the order Redact uses them.</remarks>
    public string RedactSecrets(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return content;
        }

        var redacted = UrlCredentialPattern().Replace(content, "$1[REDACTED_SECRET]@");
        redacted = JwtPattern().Replace(redacted, "[REDACTED_SECRET]");
        redacted = ProviderKeyPattern().Replace(redacted, "[REDACTED_SECRET]");
        redacted = QuerySecretPattern().Replace(redacted, "$1[REDACTED_SECRET]");
        redacted = SecretAssignmentPattern().Replace(redacted, "$1: [REDACTED_SECRET]");
        redacted = BearerTokenPattern().Replace(redacted, "$1 [REDACTED_SECRET]");
        redacted = BasicTokenPattern().Replace(redacted, "$1 [REDACTED_SECRET]");
        redacted = CreditCardLikePattern().Replace(redacted, "[REDACTED_NUMBER]");
        return redacted;
    }
}
