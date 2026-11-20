// File: PlatformIdentityGuard.cs
// S1 (W35; threat model connection-wizard.md 5.6.6): keeps the relational engine off the platform's own databases by the RESOLVED SERVER IDENTITY, not by host text. SqlServerCallSession
// runs the fixed identity query (SqlServerMetadataQueries.PlatformIdentity) immediately after the connection opens, before the session-settings batch, the DB_NAME() check or any other
// command, and asks this guard to compare the answer with the Runner's start-up fingerprint of its own platform databases. Refusals:
//   * the target's database GUID equals a platform database GUID;
//   * the target's non-null availability-group id equals a platform one (another replica of the same database);
//   * the target's (machine, instance) pair equals a platform pair, case-insensitively, OUTSIDE Development; in Development an instance match refuses only when the target's database name is a
//     platform database name (the demo lab shares the developer's instance).
// Aliases (localhost, 127.0.0.1, ".", the machine name, a DNS name, a port) cannot bypass it: the values come from the server after the TDS login. A hostile customer server can only make
// itself look like ours, and then it refuses itself. The query failing or returning no row is also a refusal (PLATFORM_IDENTITY_CHECK_FAILED).

using System.Data.Common;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>Compares a target's identity with the platform fingerprint.</summary>
internal static class PlatformIdentityGuard
{
    /// <summary>Decides whether a target identity is one of the platform's databases.</summary>
    /// <param name="target">The identity the server reported after login.</param>
    /// <param name="fingerprint">The platform fingerprint.</param>
    /// <param name="isDevelopment">True in the Development environment (the instance rule is narrowed to database names).</param>
    /// <returns>TARGET_IS_PLATFORM when the target is a platform database, else null.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A database GUID match refuses, whatever else differs.
    /// 2. A non-null availability-group id match refuses.
    /// 3. A (machine, instance) match, ordinal and case-insensitive, refuses outside Development; in Development it refuses only for a platform database name.
    /// </remarks>
    public static string? Evaluate(PlatformDatabaseIdentity target, PlatformFingerprint fingerprint, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fingerprint);
        foreach (var platform in fingerprint.Identities)
        {
            if (platform.DatabaseGuid != Guid.Empty && platform.DatabaseGuid == target.DatabaseGuid)
            {
                return RelationalErrorCodes.TargetIsPlatform;
            }

            if (platform.GroupDatabaseId is { } group && target.GroupDatabaseId is { } targetGroup && group == targetGroup)
            {
                return RelationalErrorCodes.TargetIsPlatform;
            }

            var sameInstance = string.Equals(platform.MachineName, target.MachineName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(platform.InstanceName, target.InstanceName, StringComparison.OrdinalIgnoreCase);
            if (sameInstance && (!isDevelopment || fingerprint.Identities.Any(p => string.Equals(p.DatabaseName, target.DatabaseName, StringComparison.OrdinalIgnoreCase))))
            {
                return RelationalErrorCodes.TargetIsPlatform;
            }
        }

        return null;
    }

    /// <summary>Runs the fixed identity query on an open connection and reads the one row.</summary>
    /// <param name="command">A command already bound to the open connection (the caller sets its timeout); its text is replaced here by the constant query.</param>
    /// <param name="cancellationToken">Cancellation (the call's deadline).</param>
    /// <param name="queryOverrideForTests">TEST SEAM (internal): replaces the constant query to prove that a failing or empty identity query refuses the connection. Null in production.</param>
    /// <returns>The identity, or null when the query returned no row or an unexpected shape.</returns>
    /// <remarks>Steps: set the constant text, read one row, map the five columns (a NULL machine, instance or database name, or a NULL GUID, is an unusable answer).</remarks>
    public static async Task<PlatformDatabaseIdentity?> ReadIdentityAsync(DbCommand command, CancellationToken cancellationToken, string? queryOverrideForTests = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.CommandText = queryOverrideForTests ?? SqlServerMetadataQueries.PlatformIdentity;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.FieldCount != 5)
        {
            return null;
        }

        if (reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(4))
        {
            return null;
        }

        return new PlatformDatabaseIdentity(
            reader.GetString(0), reader.GetString(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetString(4));
    }
}
