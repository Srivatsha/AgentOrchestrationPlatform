// File: WriteRightsTarget.cs
// build-project-connections-b revision cycle 1 (SE-B11, blocking finding): the ONE pure function that fingerprints "the login and destination a Connection Test tested". The Runner writes the
// digest into connectors.RelationalIntrospectionJobs.TestedTargetSha256 when it completes a Test job; the Platform API's approval recomputes it from the revision's CURRENT credential pair and
// details and accepts the Test as write-rights evidence only when both are equal. Both sides call THIS code (RelationalEngine.Domain references nothing, so Runner and Platform API share it
// without a new project reference). No I/O; the digest never leaves a database column and the names that went in are never logged.

using System.Security.Cryptography;
using System.Text;

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>Canonical digest of the credential pair and destination a Connection Test used.</summary>
public static class WriteRightsTarget
{
    /// <summary>Version tag of the canonical form; a change of rule changes the tag so old digests never match by accident.</summary>
    public const string FormVersion = "wrt1";

    /// <summary>
    /// Computes the digest.
    /// </summary>
    /// <param name="credentialTargetType">The revision's credential target type, as stored (null when none). Compared case-sensitively, as stored.</param>
    /// <param name="credentialScopeName">The revision's credential scope name, as stored (null when none). Compared case-sensitively, as stored: a different case is a different pair (fail-closed).</param>
    /// <param name="server">The details' server; compared case-insensitively (lower-invariant), host names are case-insensitive.</param>
    /// <param name="port">The details' port.</param>
    /// <param name="database">The details' database name; compared case-insensitively (lower-invariant), matching the engine's check of DB_NAME().</param>
    /// <returns>64 lower-case hex characters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build the canonical text: the form version, then each field as its UTF-16 length, a colon and its text (a missing pair part is length -1), separated by a newline, so no field can
    ///    bleed into the next one.
    /// 2. Server and database are lower-cased with the invariant culture; the pair is used exactly as stored; the port is its decimal text.
    /// 3. SHA-256 of the UTF-8 bytes, lower-case hex.
    /// </remarks>
    public static string Hash(string? credentialTargetType, string? credentialScopeName, string server, int port, string database)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(database);
        var text = new StringBuilder(FormVersion);
        Append(text, credentialTargetType);
        Append(text, credentialScopeName);
        Append(text, server.ToLowerInvariant());
        Append(text, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(text, database.ToLowerInvariant());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    /// <summary>Appends one length-prefixed field to the canonical text.</summary>
    /// <param name="builder">The canonical text being built.</param>
    /// <param name="value">The field, or null.</param>
    private static void Append(StringBuilder builder, string? value)
    {
        builder.Append('\n');
        if (value is null)
        {
            builder.Append("-1:");
            return;
        }

        builder.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(value);
    }
}
