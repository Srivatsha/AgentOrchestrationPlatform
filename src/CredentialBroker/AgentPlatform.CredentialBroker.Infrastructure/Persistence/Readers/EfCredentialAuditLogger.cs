// File: EfCredentialAuditLogger.cs
// The real implementation of IAuditLogger, writing into the real, insert-only
// security.CredentialAuditLog table. Every call is a bare Add + SaveChangesAsync - there is no
// code path in this class that ever attaches, tracks-for-update, or removes an existing row,
// consistent with the table's real DENY UPDATE/DELETE grant for the application role.
//
// REAL BUG FOUND AND FIXED DURING THIS CHUNK'S OWN INTEGRATION TESTING (kept as a comment so
// the reasoning survives, not just the fix): security.CredentialAuditLog.Reason is
// NVARCHAR(200) (data-model-specification.md §4.5). PolicyEvaluatorService's Allow reason text
// includes a RunId and TenantId (each a 36-character Guid) plus a scope name, and the first,
// unguarded version of this class let SqlException("String or binary data would be truncated")
// propagate straight out of a passing-looking Allow request - discovered only by actually
// running RequestAsync_RealRunningRunWithAuthorizedScope_Allows_AndWritesRealAuditRow against
// the real table, not by unit tests against fakes (which never enforce a column's real max
// length). Fixed at both ends: the reason templates were shortened, AND this method now
// defensively truncates before insert - because a write that could throw here would break the
// audit-before-response guarantee outright (a request that should have succeeded would instead
// fail with a raw database exception, mid-write, without ever completing its own audit trail).

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

/// <summary>Writes one immutable row per call into the real <c>security.CredentialAuditLog</c> table.</summary>
public sealed class EfCredentialAuditLogger : IAuditLogger
{
    private readonly CredentialBrokerDbContext _dbContext;

    /// <summary>Creates the logger over the given <see cref="CredentialBrokerDbContext"/>.</summary>
    /// <param name="dbContext">The narrow DbContext mapped to this component's four tables.</param>
    public EfCredentialAuditLogger(CredentialBrokerDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <summary>The real column length of <c>security.CredentialAuditLog.Reason</c> (data-model-specification.md §4.5).</summary>
    private const int ReasonMaxLength = 200;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the Application-layer CredentialAuditEntry onto the EF-mapped
    ///    CredentialAuditLogRecord shape, generating a fresh AuditId client-side.
    /// 2. Defensively truncate Reason to the real column's max length - see this file's header
    ///    for the real truncation bug this guards against.
    /// 3. Add it to the DbContext and SaveChangesAsync - a single INSERT, never an UPDATE.
    /// 4. Await completion before returning, so the caller (CredentialBrokerService) can be
    ///    certain the row exists in the database before it returns or throws to its own caller.
    /// </remarks>
    public async Task RecordAsync(CredentialAuditEntry entry)
    {
        var record = new CredentialAuditLogRecord
        {
            AuditId = Guid.NewGuid(),
            RunId = entry.RunId.Value,
            TargetType = entry.TargetType,
            ScopeName = entry.ScopeName,
            Decision = entry.Decision,
            Reason = Truncate(entry.Reason, ReasonMaxLength),
            IssuedAt = entry.IssuedAt?.UtcDateTime,
            ExpiresAt = entry.ExpiresAt?.UtcDateTime,
            RevokedAt = entry.RevokedAt?.UtcDateTime,
        };

        _dbContext.CredentialAuditLog.Add(record);
        try
        {
            await _dbContext.SaveChangesAsync().ConfigureAwait(false);
        }
        catch
        {
            // The context is shared for the whole request: a failed row must not stay tracked and be retried by the next SaveChanges
            // (the lease store's, or a later audit row), which would turn one failure into several.
            _dbContext.ChangeTracker.Clear();
            throw;
        }
    }

    /// <summary>Truncates a string to at most <paramref name="maxLength"/> characters, or returns it unchanged (including <see langword="null"/>) if already within bounds.</summary>
    /// <param name="value">The string to truncate.</param>
    /// <param name="maxLength">The maximum length to allow.</param>
    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;
}
