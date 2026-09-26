// File: EfSlaEscalationStore.cs
// The concrete ISlaEscalationStore - a plain insert-only writer for hitl.SlaEscalations. See
// ISlaEscalationStore.cs's header for why "cancelling pending escalation notifications on
// resolution" needs no Cancel/Delete method on this store at all.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="ISlaEscalationStore"/>.</summary>
public sealed class EfSlaEscalationStore : ISlaEscalationStore
{
    private readonly ApprovalsHitlDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The EF Core context <c>hitl.SlaEscalations</c> is written through.</param>
    public EfSlaEscalationStore(ApprovalsHitlDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    public async Task RecordAsync(ApprovalTaskId taskId, UserId escalatedTo, DateTimeOffset escalatedAt, string reason)
    {
        _db.SlaEscalations.Add(new Records.SlaEscalationRecord
        {
            EscalationId = Guid.NewGuid(),
            ApprovalTaskId = taskId.Value,
            EscalatedTo = escalatedTo.Value,
            EscalatedAt = escalatedAt.UtcDateTime,
            Reason = reason,
        });

        await _db.SaveChangesAsync().ConfigureAwait(false);
    }
}
