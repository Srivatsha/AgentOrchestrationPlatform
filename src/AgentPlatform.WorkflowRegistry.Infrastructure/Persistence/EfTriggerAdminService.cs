// File: EfTriggerAdminService.cs
// EF Core ITriggerAdminService. registry.Triggers carries no TenantId (see
// WorkflowRegistryDbContext's header), so tenant isolation here follows the context's documented
// pattern: every operation first resolves the owning WorkflowDefinition - which IS globally
// tenant-filtered - and only then touches Triggers by WorkflowId. A workflow of another tenant is
// therefore indistinguishable from a missing one (WorkflowNotFoundException), never a leak.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Cronos;
using Microsoft.EntityFrameworkCore;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="ITriggerAdminService"/>.</summary>
public sealed class EfTriggerAdminService : ITriggerAdminService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly WorkflowRegistryDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the service.</summary>
    /// <param name="db">The tenant-filtered registry context.</param>
    /// <param name="timeProvider">Clock, injectable so next-fire computation is testable.</param>
    public EfTriggerAdminService(WorkflowRegistryDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TriggerSummary>> ListAsync(WorkflowId workflowId, CancellationToken cancellationToken = default)
    {
        await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);

        var records = await _db.Triggers.AsNoTracking()
            .Where(t => t.WorkflowId == workflowId.Value)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = records.Select(r => r.TriggerId).ToList();
        var lastFired = await _db.TriggerFireLog.AsNoTracking()
            .Where(f => ids.Contains(f.TriggerId))
            .GroupBy(f => f.TriggerId)
            .Select(g => new { TriggerId = g.Key, Last = g.Max(x => x.FiredAt) })
            .ToDictionaryAsync(x => x.TriggerId, x => x.Last, cancellationToken).ConfigureAwait(false);

        // The table has no CreatedAt column, so there is no true "newest first"; order by type then
        // id for a stable list instead of pretending to an order that does not exist.
        return records
            .OrderBy(r => r.TriggerType, StringComparer.Ordinal).ThenBy(r => r.TriggerId)
            .Select(r => ToSummary(r, lastFired.TryGetValue(r.TriggerId, out var last) ? last : null))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<CreatedTrigger> CreateCronAsync(WorkflowId workflowId, string cronExpression, CancellationToken cancellationToken = default)
    {
        await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);

        var expression = (cronExpression ?? string.Empty).Trim();
        try
        {
            // Reject a bad expression here, with a message the author can act on, instead of
            // storing a trigger that would only ever log a fault in the scheduler.
            CronExpression.Parse(expression);
        }
        catch (CronFormatException ex)
        {
            throw new ArgumentException($"'{expression}' is not a valid 5-field cron expression: {ex.Message}", nameof(cronExpression), ex);
        }

        var record = new TriggerRecord
        {
            TriggerId = Guid.NewGuid(),
            WorkflowId = workflowId.Value,
            TriggerType = "Cron",
            ConfigJson = JsonSerializer.Serialize(new CronConfig { CronExpression = expression }),
            IsEnabled = true,
        };
        _db.Triggers.Add(record);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedTrigger(ToSummary(record, null), null);
    }

    /// <inheritdoc />
    public async Task<CreatedTrigger> CreateWebhookAsync(WorkflowId workflowId, CancellationToken cancellationToken = default)
    {
        await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);

        // 32 random bytes from the OS CSPRNG; only the SHA-256 hash is stored (WebhookTrigger
        // compares hashes in constant time), so the plaintext below is the one and only copy.
        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

        var record = new TriggerRecord
        {
            TriggerId = Guid.NewGuid(),
            WorkflowId = workflowId.Value,
            TriggerType = "Webhook",
            ConfigJson = JsonSerializer.Serialize(new WebhookConfig { SharedSecretHash = hash }),
            IsEnabled = true,
        };
        _db.Triggers.Add(record);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedTrigger(ToSummary(record, null), secret);
    }

    /// <inheritdoc />
    public async Task<TriggerSummary?> SetEnabledAsync(WorkflowId workflowId, TriggerId triggerId, bool enabled, CancellationToken cancellationToken = default)
    {
        await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);

        // Matching on WorkflowId as well as TriggerId stops a caller flipping a trigger that belongs
        // to a workflow of ANOTHER tenant by guessing its id under their own workflow's route.
        var record = await _db.Triggers
            .SingleOrDefaultAsync(t => t.TriggerId == triggerId.Value && t.WorkflowId == workflowId.Value, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        record.IsEnabled = enabled;
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var last = await _db.TriggerFireLog.AsNoTracking()
            .Where(f => f.TriggerId == record.TriggerId)
            .MaxAsync(f => (DateTime?)f.FiredAt, cancellationToken).ConfigureAwait(false);
        return ToSummary(record, last);
    }

    /// <summary>Throws <see cref="WorkflowNotFoundException"/> unless the workflow is visible to the ambient tenant.</summary>
    private async Task EnsureWorkflowVisibleAsync(WorkflowId workflowId, CancellationToken cancellationToken)
    {
        var visible = await _db.ActiveWorkflowDefinitions.AsNoTracking()
            .AnyAsync(w => w.WorkflowId == workflowId.Value, cancellationToken).ConfigureAwait(false);
        if (!visible)
        {
            throw new WorkflowNotFoundException(workflowId);
        }
    }

    /// <summary>Projects a stored record to its display summary, computing the next cron occurrence.</summary>
    private TriggerSummary ToSummary(TriggerRecord record, DateTime? lastFiredUtc)
    {
        string? expression = null;
        DateTime? next = null;
        if (string.Equals(record.TriggerType, "Cron", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                expression = JsonSerializer.Deserialize<CronConfig>(record.ConfigJson, JsonOptions)?.CronExpression;
                if (record.IsEnabled && !string.IsNullOrWhiteSpace(expression))
                {
                    next = CronExpression.Parse(expression).GetNextOccurrence(_timeProvider.GetUtcNow().UtcDateTime);
                }
            }
            catch (Exception ex) when (ex is JsonException or CronFormatException)
            {
                // A hand-edited, unparsable row still lists (so it can be disabled); it just has no next fire.
            }
        }

        return new TriggerSummary(record.TriggerId, record.WorkflowId, record.TriggerType, record.IsEnabled, expression, next, lastFiredUtc);
    }
}
