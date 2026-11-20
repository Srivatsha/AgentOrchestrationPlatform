// File: SystemObjectRule.cs
// S2 (threat model connection-wizard.md 5.6.7, control W36): the ONE rule that decides whether a declared schema and object name may be read by readTable or described by
// describeSchema. It is shared by the read-only statement validator (R4), by RelationalManifestParser (readTable object, describeSchema objects) and by the introspection
// proposal builder, so no layer can disagree about what a system object is.
//   * Identifiers must be printable ASCII (0x20 to 0x7E) with no leading or trailing space: SQL Server ignores trailing spaces in identifiers and is width-insensitive, so "[sys ]"
//     and a fullwidth "sys" would otherwise name the system schema while looking like something else (IDENTIFIER_INVALID).
//   * Then, trimmed and compared OrdinalIgnoreCase: the schemas "sys" and "INFORMATION_SCHEMA", or an object name that starts with "sys" or "spt_", are system objects
//     (OBJECT_NOT_ALLOWED). The prefix rule has the same semantics, including the same false positive, as R4 (a user object such as dbo.SystemSettings is exposed through a view).
// Pure, no I/O.

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>The verdict of <see cref="SystemObjectRule.Check"/>.</summary>
public enum SystemObjectVerdict
{
    /// <summary>The identifiers are acceptable user objects.</summary>
    Allowed = 0,

    /// <summary>An identifier has a character outside printable ASCII or leading or trailing space.</summary>
    IdentifierInvalid = 1,

    /// <summary>The object is a system object (schema sys or INFORMATION_SCHEMA, or a sys or spt_ prefix).</summary>
    ObjectNotAllowed = 2
}

/// <summary>The shared system-object rule.</summary>
public static class SystemObjectRule
{
    /// <summary>The error code of an invalid identifier.</summary>
    public const string IdentifierInvalidCode = "IDENTIFIER_INVALID";

    /// <summary>The error code of a system object.</summary>
    public const string ObjectNotAllowedCode = "OBJECT_NOT_ALLOWED";

    /// <summary>Checks a schema and an object name.</summary>
    /// <param name="schema">The schema name as declared.</param>
    /// <param name="name">The object name as declared.</param>
    /// <returns>Allowed, IdentifierInvalid or ObjectNotAllowed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Each identifier must be non-empty printable ASCII with no leading or trailing space (else IdentifierInvalid).
    /// 2. Compare ordinally and case-insensitively: schema sys or INFORMATION_SCHEMA, or a name starting with sys or spt_, is ObjectNotAllowed.
    /// </remarks>
    public static SystemObjectVerdict Check(string? schema, string? name)
    {
        if (!IsPlainIdentifier(schema) || !IsPlainIdentifier(name))
        {
            return SystemObjectVerdict.IdentifierInvalid;
        }

        if (string.Equals(schema, "sys", StringComparison.OrdinalIgnoreCase)
            || string.Equals(schema, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase)
            || name!.StartsWith("sys", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("spt_", StringComparison.OrdinalIgnoreCase))
        {
            return SystemObjectVerdict.ObjectNotAllowed;
        }

        return SystemObjectVerdict.Allowed;
    }

    /// <summary>Gets whether a schema and name name a system object or an invalid identifier (anything but Allowed).</summary>
    /// <param name="schema">The schema name.</param>
    /// <param name="name">The object name.</param>
    /// <returns>True when the pair is not an acceptable user object.</returns>
    public static bool IsSystemObject(string? schema, string? name) => Check(schema, name) != SystemObjectVerdict.Allowed;

    /// <summary>Gets whether one name is the system schema sys or INFORMATION_SCHEMA, after trimming and ignoring case (used by the statement validator for every name part).</summary>
    /// <param name="text">The identifier part.</param>
    /// <returns>True for sys or INFORMATION_SCHEMA.</returns>
    public static bool IsSystemSchema(string text)
    {
        var trimmed = text.Trim();
        return string.Equals(trimmed, "sys", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Gets whether an object name starts with sys or spt_, after trimming and ignoring case.</summary>
    /// <param name="text">The object name.</param>
    /// <returns>True for a system-object prefix.</returns>
    public static bool HasSystemObjectPrefix(string text)
    {
        var trimmed = text.Trim();
        return trimmed.StartsWith("sys", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("spt_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Maps a verdict to its stable error code.</summary>
    /// <param name="verdict">A non-Allowed verdict.</param>
    /// <returns>IDENTIFIER_INVALID or OBJECT_NOT_ALLOWED.</returns>
    public static string CodeFor(SystemObjectVerdict verdict) => verdict == SystemObjectVerdict.IdentifierInvalid ? IdentifierInvalidCode : ObjectNotAllowedCode;

    /// <summary>Gets whether text is a plain identifier: non-empty, printable ASCII only, no leading or trailing space.</summary>
    /// <param name="text">The identifier.</param>
    /// <returns>True for a plain identifier.</returns>
    private static bool IsPlainIdentifier(string? text)
    {
        if (string.IsNullOrEmpty(text) || text[0] == ' ' || text[^1] == ' ')
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c < 0x20 || c > 0x7E)
            {
                return false;
            }
        }

        return true;
    }
}
