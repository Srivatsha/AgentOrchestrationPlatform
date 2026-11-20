// File: AuditSecretGuard.cs
// The guard that keeps secret-shaped text out of the audit table. Every string an event supplies (attribute values and the typed text columns) is
// tested here at write time; a match REFUSES the write. The patterns reuse the platform's existing definitions: the secret-shaped value rules of the
// tool catalog (SecretLikeContent: authorization headers, PEM private keys, JWTs, AWS access keys, connection-string passwords) and the production
// secret guard (Password=/Pwd= fragments, "PRIVATE KEY-----"), extended with the shapes the vault chunk introduced (long base64 and hex runs, vault
// path prefixes, key=value assignments of secret-like names, connection-string fragments) and LLM provider key prefixes (PA-F13).
//
// False positives are accepted on purpose: an audit event that cannot be written because a value looked like a secret is a bug to fix at the call
// site (do not put that value in the event), never a reason to loosen the guard. The guard reports only the NAME of the pattern that matched, never
// the value. Network fields captured from the connection (user agent) are sanitized instead of guarded, because an attacker chooses them and must not
// be able to suppress their own audit row by sending a secret-shaped header.

using System.Text.RegularExpressions;

namespace AgentPlatform.Audit.Domain;

/// <summary>Detects secret-shaped text.</summary>
public sealed class AuditSecretGuard
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly (string Name, Regex Pattern)[] Patterns =
    {
        ("PemBlock", Make(@"-----BEGIN [A-Z ]*-----|PRIVATE KEY-----")),
        ("Jwt", Make(@"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*")),
        ("AuthorizationHeader", Make(@"^\s*(Bearer|Basic)\s+\S", RegexOptions.IgnoreCase)),
        ("AwsAccessKey", Make(@"(?<![A-Za-z0-9])(AKIA|ASIA)[A-Z0-9]{16}(?![A-Za-z0-9])")),
        ("ConnectionStringPassword", Make(@"(?:^|[;\s])(?:password|pwd)\s*=", RegexOptions.IgnoreCase)),
        ("ConnectionStringFragment", Make(@"(?:^|;)\s*(?:server|data source|user id|uid|initial catalog)\s*=[^;]*;", RegexOptions.IgnoreCase)),
        ("SecretAssignment", Make(@"(?:password|passwd|pwd|secret|api[_-]?key|access[_-]?key|client[_-]?secret)\s*[=:]\s*[""']?[^\s""';,]{3,}", RegexOptions.IgnoreCase)),
        ("TokenAssignment", Make(@"(?:token|bearer)\s*=\s*[^\s;&]{6,}", RegexOptions.IgnoreCase)),
        ("SignatureParameter", Make(@"[?&;]sig=", RegexOptions.IgnoreCase)),
        ("LongBase64Run", Make(@"[A-Za-z0-9+/]{40,}={0,2}")),
        ("LongHexRun", Make(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{32,}(?![0-9A-Fa-f])")),
        ("VaultPath", Make(@"(?:^|[\s""'/])(?:secret|kv)/data/|vault://|sys/leases/|database/creds/|(?:^|[\s""'/])credentials/[0-9a-f]{8}-[0-9a-f]{4}-", RegexOptions.IgnoreCase)),
        // PA-F13: LLM provider key prefixes (OpenAI and Anthropic "sk-", Google "AIza", Groq "gsk_", xAI "xai-", Hugging Face "hf_"), so a short
        // or underscore-free key typed into an audited route segment is refused even when it is too short for the long-run rules.
        ("ProviderApiKey", Make(@"(?<![A-Za-z0-9])(?:sk-[A-Za-z0-9_-]{16,}|AIza[0-9A-Za-z_-]{30,}|gsk_[A-Za-z0-9]{20,}|xai-[A-Za-z0-9]{20,}|hf_[A-Za-z0-9]{20,})")),
    };

    private readonly string[] _extraForbidden;

    /// <summary>Creates a guard.</summary>
    /// <param name="extraForbiddenFragments">Extra literal fragments that must never appear (for example the host's configured vault path prefix); blank entries are ignored.</param>
    public AuditSecretGuard(IEnumerable<string>? extraForbiddenFragments = null)
    {
        _extraForbidden = (extraForbiddenFragments ?? Array.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
    }

    /// <summary>Gets the shared guard with the built-in patterns only.</summary>
    public static AuditSecretGuard Default { get; } = new();

    /// <summary>Tells which pattern, if any, the text matches.</summary>
    /// <param name="value">The text to test.</param>
    /// <returns>The NAME of the first matching pattern, or null when the text is not secret-shaped. A pattern that times out counts as a match (fail closed).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Blank text never matches.
    /// 2. Test the extra literal fragments, then every built-in pattern with a short timeout.
    /// 3. A regex timeout is treated as a match: refusing is the safe answer.
    /// </remarks>
    public string? FindMatch(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        foreach (var fragment in _extraForbidden)
        {
            if (value.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return "ConfiguredFragment";
            }
        }

        foreach (var (name, pattern) in Patterns)
        {
            try
            {
                if (pattern.IsMatch(value))
                {
                    return name;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return name + "Timeout";
            }
        }

        return null;
    }

    /// <summary>Builds one compiled pattern with the guard's timeout.</summary>
    /// <param name="pattern">The expression.</param>
    /// <param name="options">Extra options.</param>
    /// <returns>The regex.</returns>
    private static Regex Make(string pattern, RegexOptions options = RegexOptions.None) =>
        new(pattern, options | RegexOptions.Compiled | RegexOptions.CultureInvariant, MatchTimeout);
}
