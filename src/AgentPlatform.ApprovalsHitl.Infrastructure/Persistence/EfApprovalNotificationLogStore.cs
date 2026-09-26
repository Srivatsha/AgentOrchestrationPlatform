// File: EfApprovalNotificationLogStore.cs
// The concrete IApprovalNotificationLogStore - a plain insert-only writer for hitl.NotificationLog,
// with no tenant concern of its own (it is never queried back by tenant; it links to a task by
// ApprovalTaskId alone, per data-model-specification.md §4.4).

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IApprovalNotificationLogStore"/>.</summary>
public sealed class EfApprovalNotificationLogStore : IApprovalNotificationLogStore
{
    private readonly ApprovalsHitlDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The EF Core context <c>hitl.NotificationLog</c> is written through.</param>
    public EfApprovalNotificationLogStore(ApprovalsHitlDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    public async Task RecordAsync(ApprovalTaskId taskId, string channel, string sentTo, DateTimeOffset sentAt, NotificationResult result)
    {
        _db.NotificationLog.Add(new NotificationLogRecord
        {
            NotificationId = Guid.NewGuid(),
            ApprovalTaskId = taskId.Value,
            Channel = channel,
            SentTo = sentTo,
            SentAt = sentAt.UtcDateTime,
            DeliveryStatus = result.Success ? "Delivered" : "Failed",
        });

        await _db.SaveChangesAsync().ConfigureAwait(false);
    }
}
