// File: EfTriggerAdminService.cs
// EF Core ITriggerAdminService. registry.Triggers carries no TenantId (see
// WorkflowRegistryDbContext's header), so tenant isolation here follows the context's documented
// pattern: every operation first resolves the owning WorkflowDefinition - which IS globally
// tenant-filtered - and only then touches Triggers by WorkflowId. A workflow of another tenant is
// therefore indistinguishable from a missing one (WorkflowNotFoundException), never a leak.
//
// build-queue-consumer: Queue triggers. The same pattern decides the queue: the workflow's own tenant and project (read from the filtered definition, never from the request)
// are handed to IQueueTriggerTargets, and a queue that is missing, foreign or in another project is ONE outcome (QueueTargetNotFoundException). The concurrency limit is
// checked against the tenant's ceiling. Delete is a soft delete (DeletedAt), because execution.RunHistory and the fire log keep their foreign keys to the trigger.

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
    private readonly IQueueTriggerTargets _queueTargets;

    /// <summary>Creates the service.</summary>
    /// <param name="db">The tenant-filtered registry context.</param>
    /// <param name="timeProvider">Clock, injectable so next-fire computation is testable.</param>
    /// <param name="queueTargets">Looks up the queue a Queue trigger names and the tenant's concurrency ceiling.</param>
    public EfTriggerAdminService(WorkflowRegistryDbContext db, TimeProvider timeProvider, IQueueTriggerTargets queueTargets)
    {
        _db = db;
        _timeProvider = timeProvider;
        _queueTargets = queueTargets;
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
    /// <remarks>
    /// Steps:
    /// 1. Resolve the workflow through the tenant filter and take its tenant and project from the definition (never from the request).
    /// 2. Default the limit to 1 and require it to be at least 1 and at most the tenant's ceiling (ArgumentException otherwise, which the route answers with 400).
    /// 3. Require the queue to exist in that tenant AND in that same project (QueueTargetNotFoundException otherwise: missing, foreign and other-project are one answer).
    /// 4. Store the trigger enabled, with {"queueId", "maxConcurrency"} as its configuration.
    /// </remarks>
    public async Task<CreatedTrigger> CreateQueueAsync(WorkflowId workflowId, Guid queueId, int? maxConcurrency, CancellationToken cancellationToken = default)
    {
        var workflow = await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);
        var limit = maxConcurrency ?? 1;
        await EnsureLimitAllowedAsync(workflow.TenantId, limit, cancellationToken).ConfigureAwait(false);
        await EnsureQueueIsValidTargetAsync(workflow, queueId, cancellationToken).ConfigureAwait(false);

        var record = new TriggerRecord
        {
            TriggerId = Guid.NewGuid(),
            WorkflowId = workflowId.Value,
            TriggerType = QueueTriggerConfig.TriggerType,
            ConfigJson = new QueueTriggerConfig(queueId, limit).ToJson(),
            IsEnabled = true,
        };
        _db.Triggers.Add(record);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new CreatedTrigger(ToSummary(record, null), null);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the workflow through the tenant filter; load the trigger by id AND workflow (a trigger of another workflow is not found).
    /// 2. Only a Queue trigger can be updated; anything else is not found here.
    /// 3. Check the limit against the tenant ceiling and re-check the queue target, then store the new configuration.
    /// </remarks>
    public async Task<TriggerSummary?> UpdateQueueTriggerAsync(WorkflowId workflowId, TriggerId triggerId, int maxConcurrency, CancellationToken cancellationToken = default)
    {
        var workflow = await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);
        var record = await _db.Triggers
            .SingleOrDefaultAsync(t => t.TriggerId == triggerId.Value && t.WorkflowId == workflowId.Value, cancellationToken)
            .ConfigureAwait(false);
        if (record is null
            || !string.Equals(record.TriggerType, QueueTriggerConfig.TriggerType, StringComparison.Ordinal)
            || !QueueTriggerConfig.TryParse(record.ConfigJson, out var current))
        {
            return null;
        }

        await EnsureLimitAllowedAsync(workflow.TenantId, maxConcurrency, cancellationToken).ConfigureAwait(false);
        await EnsureQueueIsValidTargetAsync(workflow, current.QueueId, cancellationToken).ConfigureAwait(false);

        record.ConfigJson = new QueueTriggerConfig(current.QueueId, maxConcurrency).ToJson();
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToSummary(record, await LastFiredAsync(record.TriggerId, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<TriggerSummary?> SetEnabledAsync(WorkflowId workflowId, TriggerId triggerId, bool enabled, CancellationToken cancellationToken = default)
    {
        var workflow = await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);

        // Matching on WorkflowId as well as TriggerId stops a caller flipping a trigger that belongs
        // to a workflow of ANOTHER tenant by guessing its id under their own workflow's route.
        var record = await _db.Triggers
            .SingleOrDefaultAsync(t => t.TriggerId == triggerId.Value && t.WorkflowId == workflowId.Value, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        // Enabling a Queue trigger re-checks the queue (it may have been moved to another project since the trigger was made).
        if (enabled && string.Equals(record.TriggerType, QueueTriggerConfig.TriggerType, StringComparison.Ordinal))
        {
            if (!QueueTriggerConfig.TryParse(record.ConfigJson, out var config))
            {
                throw new QueueTargetNotFoundException();
            }

            await EnsureQueueIsValidTargetAsync(workflow, config.QueueId, cancellationToken).ConfigureAwait(false);
        }

        record.IsEnabled = enabled;
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return ToSummary(record, await LastFiredAsync(record.TriggerId, cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the workflow through the tenant filter; load the trigger by id AND workflow (others are not found).
    /// 2. Set DeletedAt and disable it in one save. The row stays: run history and the fire log keep their foreign keys to it.
    /// 3. Return the trigger as it was, so the caller can audit what was removed. Works for every trigger type.
    /// </remarks>
    public async Task<TriggerSummary?> DeleteAsync(WorkflowId workflowId, TriggerId triggerId, CancellationToken cancellationToken = default)
    {
        await EnsureWorkflowVisibleAsync(workflowId, cancellationToken).ConfigureAwait(false);

        var record = await _db.Triggers
            .SingleOrDefaultAsync(t => t.TriggerId == triggerId.Value && t.WorkflowId == workflowId.Value, cancellationToken)
            .ConfigureAwait(false);
        if (record is null)
        {
            return null;
        }

        var summary = ToSummary(record, await LastFiredAsync(record.TriggerId, cancellationToken).ConfigureAwait(false));
        record.IsEnabled = false;
        record.DeletedAt = _timeProvider.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return summary;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Begin a transaction on the scoped context (every SaveChanges inside joins it).
    /// 2. Run the work; commit when it returns. Any exception rolls the transaction back (dispose without commit) and propagates, so the change does not stand.
    /// The registry context is configured without a retrying execution strategy, so a manual transaction is allowed.
    /// </remarks>
    public async Task<T> RunAtomicallyAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var result = await work(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>The visible workflow's own tenant and project, as read from its (tenant-filtered) definition.</summary>
    /// <param name="TenantId">The workflow's tenant.</param>
    /// <param name="ProjectId">The workflow's project, if any.</param>
    private sealed record VisibleWorkflow(Guid TenantId, Guid? ProjectId);

    /// <summary>Throws <see cref="WorkflowNotFoundException"/> unless the workflow is visible to the ambient tenant; returns its own tenant and project.</summary>
    private async Task<VisibleWorkflow> EnsureWorkflowVisibleAsync(WorkflowId workflowId, CancellationToken cancellationToken)
    {
        var rows = await _db.ActiveWorkflowDefinitions.AsNoTracking()
            .Where(w => w.WorkflowId == workflowId.Value)
            .Select(w => new { w.TenantId, w.ProjectId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        return new VisibleWorkflow(rows[0].TenantId.Value, rows[0].ProjectId);
    }

    /// <summary>Requires 1 &lt;= limit &lt;= the tenant's Queue trigger concurrency ceiling.</summary>
    private async Task EnsureLimitAllowedAsync(Guid tenantId, int limit, CancellationToken cancellationToken)
    {
        if (limit < 1)
        {
            throw new ArgumentException("maxConcurrency must be at least 1.", nameof(limit));
        }

        var ceiling = await _queueTargets.GetConcurrencyCeilingAsync(tenantId, cancellationToken).ConfigureAwait(false);
        if (limit > ceiling)
        {
            throw new TriggerLimitAboveCeilingException(limit, ceiling);
        }
    }

    /// <summary>Throws <see cref="QueueTargetNotFoundException"/> unless the queue exists in the workflow's tenant and in the workflow's project.</summary>
    private async Task EnsureQueueIsValidTargetAsync(VisibleWorkflow workflow, Guid queueId, CancellationToken cancellationToken)
    {
        var queue = await _queueTargets.FindQueueAsync(workflow.TenantId, queueId, cancellationToken).ConfigureAwait(false);
        if (queue is null || queue.ProjectId != workflow.ProjectId)
        {
            throw new QueueTargetNotFoundException();
        }
    }

    /// <summary>The most recent recorded fire of a trigger, if any.</summary>
    private async Task<DateTime?> LastFiredAsync(Guid triggerId, CancellationToken cancellationToken) =>
        await _db.TriggerFireLog.AsNoTracking()
            .Where(f => f.TriggerId == triggerId)
            .MaxAsync(f => (DateTime?)f.FiredAt, cancellationToken).ConfigureAwait(false);

    /// <summary>Projects a stored record to its display summary, computing the next cron occurrence and reading a Queue trigger's settings.</summary>
    private TriggerSummary ToSummary(TriggerRecord record, DateTime? lastFiredUtc)
    {
        string? expression = null;
        DateTime? next = null;
        Guid? queueId = null;
        int? maxConcurrency = null;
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
        else if (string.Equals(record.TriggerType, QueueTriggerConfig.TriggerType, StringComparison.OrdinalIgnoreCase)
                 && QueueTriggerConfig.TryParse(record.ConfigJson, out var config))
        {
            queueId = config.QueueId;
            maxConcurrency = config.MaxConcurrency;
        }

        return new TriggerSummary(record.TriggerId, record.WorkflowId, record.TriggerType, record.IsEnabled, expression, next, lastFiredUtc, queueId, maxConcurrency);
    }
}
