// File: RowVersionToken.cs
// The publish concurrency token (spec section 21, "publish what was reviewed"). A version's SQL
// rowversion is exposed to clients as 16 hex characters (the ETag body, also a body field) and comes
// back on publish as an If-Match value. This type is the one place that formats and parses it. A token
// can only ADD a refusal: the store still takes its own lock and runs every rule before or after it,
// whatever the token says. Nothing here trusts a client value: parsing is a strict allowlist.

using AgentPlatform.AgentCatalog.Domain.Exceptions;

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Formats and parses the version token carried in ETag and If-Match.</summary>
public static class RowVersionToken
{
    /// <summary>The length of a token: a SQL rowversion is 8 bytes, written as hex.</summary>
    public const int HexLength = 16;

    /// <summary>Formats a SQL rowversion as its token.</summary>
    /// <param name="rowVersion">The 8-byte rowversion read from SQL.</param>
    /// <returns>16 upper-case hex characters.</returns>
    public static string Format(byte[] rowVersion)
    {
        ArgumentNullException.ThrowIfNull(rowVersion);
        return Convert.ToHexString(rowVersion);
    }

    /// <summary>Parses a client-supplied token, refusing anything that is not exactly 16 hex characters.</summary>
    /// <param name="token">The raw value (an ETag body with its quotes already removed).</param>
    /// <returns>The 8 rowversion bytes.</returns>
    /// <exception cref="AgentCatalogPreconditionRequiredException">When the token is null or empty (no If-Match was sent).</exception>
    /// <exception cref="AgentCatalogValidationException">When the token is malformed.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Null or empty means the client sent no token: precondition required.
    /// 2. Anything other than exactly 16 hex characters (including "*", weak validators and lists) is malformed.
    /// 3. Decode to bytes.
    /// </remarks>
    public static byte[] Parse(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new AgentCatalogPreconditionRequiredException();
        }

        if (token.Length != HexLength || !token.All(Uri.IsHexDigit))
        {
            throw new AgentCatalogValidationException("The If-Match value must be the version's row version: 16 hexadecimal characters.");
        }

        return Convert.FromHexString(token);
    }
}
