// File: CredentialLoginRules.cs
// The pure rules of "logins by name" (build-browser-connection-wizard A4; owner, 2026-11-25): which connection types take a login, the target type the PLATFORM derives from the
// connection type, the credential scope name the platform derives from the connection name, and the shape limits of the name, username and password. The client never sends a
// scope or a target type. No I/O, no clock, no secret handling beyond length and NUL checks (a value is never echoed in a message).

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>Derivation and validation rules for logins by name.</summary>
public static class CredentialLoginRules
{
    /// <summary>The longest scope name (the Credential Broker's one-segment rule).</summary>
    public const int MaxScopeLength = 40;

    /// <summary>The scope used when the connection name leaves nothing usable.</summary>
    public const string EmptyScopeFallback = "login";

    /// <summary>The highest numeric suffix tried before the scope space of a name is exhausted.</summary>
    public const int MaxSuffix = 99;

    /// <summary>The longest username.</summary>
    public const int MaxUsernameLength = 256;

    /// <summary>The longest password.</summary>
    public const int MaxPasswordLength = 1024;

    /// <summary>The longest connection name or login (asset) name accepted here.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The largest request body, in bytes.</summary>
    public const int MaxBodyBytes = 8 * 1024;

    /// <summary>The target types a login can be stored for (the types the platform derives).</summary>
    public static readonly IReadOnlyList<string> LoginTargetTypes = new[] { "Browser", "Relational", "Mailbox" };

    /// <summary>Maps a connection type key to the credential target type the platform derives.</summary>
    /// <param name="connectionType">browser, sql-server or mailbox (case-insensitive).</param>
    /// <param name="targetType">Browser, Relational or Mailbox when supported.</param>
    /// <returns>True when the type takes a login by name; anything else (rest-api and the rest) is refused with LOGIN_TYPE_NOT_SUPPORTED.</returns>
    public static bool TryMapTargetType(string? connectionType, out string targetType)
    {
        switch (connectionType?.Trim().ToLowerInvariant())
        {
            case "browser":
                targetType = "Browser";
                return true;
            case "sql-server":
                targetType = "Relational";
                return true;
            case "mailbox":
                targetType = "Mailbox";
                return true;
            default:
                targetType = string.Empty;
                return false;
        }
    }

    /// <summary>Tells whether a target type is one the login routes manage (Browser, Relational or Mailbox; exact, case-sensitive: it is read from stored rows).</summary>
    /// <param name="targetType">The stored target type.</param>
    /// <returns>True for the three login target types.</returns>
    public static bool IsLoginTargetType(string? targetType) => targetType is "Browser" or "Relational" or "Mailbox";

    /// <summary>Derives the base credential scope name from a connection name.</summary>
    /// <param name="connectionName">The connection name (already validated as non-blank).</param>
    /// <returns>1 to 40 characters of a-z, 0-9 and inner hyphens.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Lower-case ASCII letters; every run of characters outside a-z0-9 (spaces, punctuation, non-ASCII letters) becomes ONE hyphen; trim hyphens from both ends.
    /// 2. When longer than 40, cut at a hyphen when possible (the 41st character is a hyphen, or the last hyphen inside the first 40), else at 40; trim a trailing hyphen.
    /// 3. When nothing is left, use "login".
    /// </remarks>
    public static string DeriveScope(string connectionName)
    {
        var builder = new System.Text.StringBuilder(connectionName.Length);
        var pendingHyphen = false;
        foreach (var c in connectionName)
        {
            var lower = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (pendingHyphen && builder.Length > 0)
                {
                    builder.Append('-');
                }

                pendingHyphen = false;
                builder.Append(lower);
            }
            else
            {
                pendingHyphen = true;
            }
        }

        var scope = builder.ToString();
        if (scope.Length > MaxScopeLength)
        {
            var prefix = scope[..MaxScopeLength];
            if (scope[MaxScopeLength] != '-')
            {
                var lastHyphen = prefix.LastIndexOf('-');
                if (lastHyphen > 0)
                {
                    prefix = prefix[..lastHyphen];
                }
            }

            scope = prefix.TrimEnd('-');
        }

        return scope.Length == 0 ? EmptyScopeFallback : scope;
    }

    /// <summary>Builds the scope name of the nth candidate: the base itself for 1, else the base (shortened to fit) plus "-n".</summary>
    /// <param name="baseScope">The derived base scope.</param>
    /// <param name="attempt">1 for the base, 2 to 99 for the suffixed candidates.</param>
    /// <returns>A name of at most 40 characters.</returns>
    public static string Candidate(string baseScope, int attempt)
    {
        if (attempt <= 1)
        {
            return baseScope;
        }

        var suffix = "-" + attempt.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var room = MaxScopeLength - suffix.Length;
        var stem = baseScope.Length > room ? baseScope[..room].TrimEnd('-') : baseScope;
        return (stem.Length == 0 ? EmptyScopeFallback : stem) + suffix;
    }

    /// <summary>Validates a username and password; the message never echoes a value.</summary>
    /// <param name="username">The username.</param>
    /// <param name="password">The password.</param>
    /// <returns>Null when valid, else the field name (username or password) that is not.</returns>
    public static string? ValidateCredentials(string? username, string? password)
    {
        if (string.IsNullOrEmpty(username) || username.Length > MaxUsernameLength || username.Contains('\0'))
        {
            return "username";
        }

        if (string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength || password.Contains('\0'))
        {
            return "password";
        }

        return null;
    }

    /// <summary>Validates a connection name or a login (asset) name: non-blank after trimming, at most 200 characters, no control characters.</summary>
    /// <param name="name">The candidate.</param>
    /// <returns>True when acceptable.</returns>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= MaxNameLength && !name.Any(char.IsControl);
}
