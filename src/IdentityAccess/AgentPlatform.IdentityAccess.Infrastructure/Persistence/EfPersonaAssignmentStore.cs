// File: EfPersonaAssignmentStore.cs
// The concrete IPersonaAssignmentStore - the single most important file in this chunk, mirroring
// hitl.ApprovalTasks.ResolveAsync's "closes the race at the database level, not in application
// code" discipline (data-engineer-agent.md's Atomic transactions section) for a materially
// different shape of invariant.
//
// ASSIGN: A SINGLE ATOMIC CONDITIONAL INSERT, NEVER READ-THEN-WRITE. AssignAsync is one
// `INSERT ... WHERE NOT EXISTS` statement - idempotent by construction: two concurrent AssignAsync
// calls for the same (TenantId, UserId, RoleId) triple can never race into a duplicate-key
// violation, because SQL Server's own row-level locking on this single statement serializes them,
// exactly like EfProjectMemberStore.UpsertAsync's MERGE does for an upsert. It does not pre-check
// that (TenantId, UserId) resolves to a real tenancy.TenantUsers membership row before inserting -
// the real, already-migrated FOREIGN KEY (TenantId, UserId) REFERENCES tenancy.TenantUsers on
// tenancy.TenantUserRoles itself is the backstop for a malformed caller, surfacing as a real
// SqlException rather than a bespoke pre-check exception type - the same scope decision
// EfApprovalTaskStore.InsertAsync's own header documents for an analogous FK.
//
// REVOKE: THE LAST-ADMIN GUARD IS A CROSS-ROW INVARIANT (A COUNT ACROSS SIBLING ROWS), WHICH A
// SINGLE-ROW CONDITIONAL UPDATE/DELETE CANNOT EXPRESS BY ITSELF - WHY A SHORT, EXPLICIT TRANSACTION
// WITH LOCK HINTS IS THE CORRECT, DELIBERATE EXCEPTION HERE. Every other conditional-write guard in
// this codebase (hitl.ApprovalTasks.ResolveAsync's `WHERE Status = 'Pending'`,
// EfProjectMemberStore.RemoveAsync's tenant-EXISTS filter) is a single-row predicate the database
// itself evaluates atomically as part of one UPDATE/DELETE statement. "Would this leave the tenant
// with zero Admins" cannot be phrased that way: it depends on how many OTHER rows exist for the same
// (TenantId, RoleId), which is a read of a row set distinct from the row being written. Only a
// revoke TARGETING the role literally named "Admin" pays this cost - every other persona's revoke
// is the plain, single-statement conditional delete above, with no extra locking at all.
//
// The guard's correctness rests on `WITH (UPDLOCK, HOLDLOCK)` on the COUNT read: HOLDLOCK forces a
// serializable-strength hold on the matching (TenantId, RoleId) row range regardless of the
// session's isolation level, and is held until this transaction commits or rolls back - not
// released after the SELECT returns the way an ordinary read lock would be. UPDLOCK additionally
// makes that hold exclusive against a SECOND concurrent transaction's own UPDLOCK request for the
// same range, so two concurrent RevokeAsync calls targeting Admin in the SAME tenant physically
// cannot both observe "2 Admins remain" and both proceed to delete - the second call blocks until
// the first's transaction ends, and then re-reads the now-updated count. This is the standard,
// documented T-SQL idiom for exactly this shape of invariant (a guarded count-then-act sequence),
// not a bespoke mechanism.
//
// THE TRANSACTION IS SHORT AND TOUCHES ONE TABLE. No external call (no LLM Gateway, no Broker
// request) ever runs while this lock is held - data-engineer-agent.md's "Atomic transactions" section
// names exactly this as a design defect to avoid, and this implementation never does it. Only
// tenancy.TenantUserRoles is touched inside the transaction (a prior, lock-free lookup resolves the
// "Admin" RoleId before the transaction even opens), so there is no cross-table lock-ordering
// concern to introduce here.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>EF Core-backed <see cref="IPersonaAssignmentStore"/>.</summary>
public sealed class EfPersonaAssignmentStore : IPersonaAssignmentStore
{
    /// <summary>The literal <c>tenancy.Roles.Name</c> the Last-Admin guard keys on - component spec
    /// §18's Responsibility section: "The last-Administrator guard keys on the role literally named
    /// Admin - not an invented 'Administrator' string."</summary>
    private const string AdminRoleName = "Admin";

    private readonly IdentityAccessDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The EF Core context.</param>
    public EfPersonaAssignmentStore(IdentityAccessDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>See this file's header for why this is a single atomic conditional insert.</remarks>
    public Task AssignAsync(Guid tenantId, Guid userId, Guid roleId) =>
        _db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId)
            SELECT {tenantId}, {userId}, {roleId}
            WHERE NOT EXISTS (
                SELECT 1 FROM tenancy.TenantUserRoles WHERE TenantId = {tenantId} AND UserId = {userId} AND RoleId = {roleId}
            );");

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the real "Admin" RoleId by Name (cheap, backed by the live UQ_Roles_Name index) -
    ///    never a hardcoded GUID.
    /// 2. If the target role is NOT Admin, run the plain, single-statement conditional DELETE - no
    ///    extra locking, since no cross-row invariant applies to any other persona.
    /// 3. If the target role IS Admin, open a short explicit transaction and apply the
    ///    UPDLOCK/HOLDLOCK-guarded count check described in this file's header before deciding
    ///    whether to delete, reject, or no-op.
    /// </remarks>
    public async Task<PersonaRevokeOutcome> RevokeAsync(Guid tenantId, Guid userId, Guid roleId)
    {
        var adminRoleId = await _db.Roles.AsNoTracking()
            .Where(r => r.Name == AdminRoleName)
            .Select(r => r.RoleId)
            .SingleOrDefaultAsync()
            .ConfigureAwait(false);

        if (roleId != adminRoleId)
        {
            return await DeleteAssignmentAsync(tenantId, userId, roleId).ConfigureAwait(false);
        }

        return await RevokeAdminWithGuardAsync(tenantId, userId, adminRoleId).ConfigureAwait(false);
    }

    /// <summary>The plain, single-statement conditional delete used for every non-Admin persona.</summary>
    private async Task<PersonaRevokeOutcome> DeleteAssignmentAsync(Guid tenantId, Guid userId, Guid roleId)
    {
        var rowsAffected = await _db.TenantUserRoles
            .Where(t => t.TenantId == tenantId && t.UserId == userId && t.RoleId == roleId)
            .ExecuteDeleteAsync()
            .ConfigureAwait(false);

        return rowsAffected > 0 ? PersonaRevokeOutcome.Revoked : PersonaRevokeOutcome.NotAssigned;
    }

    /// <summary>The Admin-targeted revoke path - see this file's header for the full locking
    /// discipline this relies on for correctness under concurrency.</summary>
    private async Task<PersonaRevokeOutcome> RevokeAdminWithGuardAsync(Guid tenantId, Guid userId, Guid adminRoleId)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);

        // EF Core 8's Database.SqlQuery<T> for a primitive result type requires the raw SQL to
        // project a column explicitly named "Value" - it has no entity type to map positionally by.
        var adminCount = await _db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM tenancy.TenantUserRoles WITH (UPDLOCK, HOLDLOCK) WHERE TenantId = {tenantId} AND RoleId = {adminRoleId}")
            .SingleAsync()
            .ConfigureAwait(false);

        var targetIsCurrentlyAssigned = await _db.TenantUserRoles
            .AnyAsync(t => t.TenantId == tenantId && t.UserId == userId && t.RoleId == adminRoleId)
            .ConfigureAwait(false);

        if (!targetIsCurrentlyAssigned)
        {
            // Idempotent: nothing to revoke. Still commit (not rollback) - we only took a read
            // lock, there is nothing to undo.
            await transaction.CommitAsync().ConfigureAwait(false);
            return PersonaRevokeOutcome.NotAssigned;
        }

        if (adminCount <= 1)
        {
            // This user's own Admin row is the sole remaining Admin assignment in this tenant -
            // reject without deleting anything.
            await transaction.RollbackAsync().ConfigureAwait(false);
            return PersonaRevokeOutcome.RejectedLastAdminGuard;
        }

        var rowsAffected = await _db.TenantUserRoles
            .Where(t => t.TenantId == tenantId && t.UserId == userId && t.RoleId == adminRoleId)
            .ExecuteDeleteAsync()
            .ConfigureAwait(false);

        await transaction.CommitAsync().ConfigureAwait(false);

        return rowsAffected > 0 ? PersonaRevokeOutcome.Revoked : PersonaRevokeOutcome.NotAssigned;
    }
}
