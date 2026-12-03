// File: ApprovalPolicy.cs
// build-simple-approvals: the tenant setting "Require a second person" and the one service every approval path asks.
//   * IApprovalSettingsStore    persistence of tenancy.TenantApprovalSettings (one row per tenant; migration 0085 seeds every tenant with "on" as DATA; a tenant with no row is treated as "on",
//                               the fail-closed answer, never as a C# default of "off").
//   * IApprovalPolicy           reads the setting and judges "may this person approve this item" through the one pure <see cref="ApprovalRule"/>; a self-approval marks the request's
//                               <see cref="SelfApprovalNote"/> and logs it, so the audit record of that request can say "self-approved".
//   * ITenantApprovalSettingsService   the Admin-only read and write of the setting; the controller passes the validated tenant and user, never a request value.
// The services that approve things (connections, links, tools, agents, promotion) take an OPTIONAL IApprovalPolicy: a host or test that wires none keeps the strict behaviour (a second person required).

using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>A tenant's stored approval setting.</summary>
/// <param name="RequireSecondPerson">True when the maker may not approve their own item.</param>
/// <param name="UpdatedAt">When it was last changed, or null when the tenant has no row.</param>
/// <param name="UpdatedByUserId">Who last changed it, or null (the seed, or no row).</param>
public sealed record TenantApprovalSettings(bool RequireSecondPerson, DateTime? UpdatedAt, Guid? UpdatedByUserId);

/// <summary>Persistence of the tenant approval setting.</summary>
public interface IApprovalSettingsStore
{
    /// <summary>Reads the tenant's row.</summary>
    /// <param name="tenantId">The tenant (from the validated caller or the run, never a request).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The row, or null when the tenant has none.</returns>
    Task<TenantApprovalSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Writes the tenant's row (insert or update in one transaction).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="requireSecondPerson">The new value.</param>
    /// <param name="actorUserId">The tenant Admin making the change.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task UpsertAsync(Guid tenantId, bool requireSecondPerson, Guid actorUserId, CancellationToken cancellationToken);
}

/// <summary>Reads the tenant setting and judges approvals with the one rule.</summary>
public interface IApprovalPolicy
{
    /// <summary>Reads "Require a second person" for a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a second person is required (also when the tenant has no row).</returns>
    Task<bool> RequireSecondPersonAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Judges one approval and, for a self-approval, marks the request.</summary>
    /// <param name="requireSecondPerson">The setting, read with <see cref="RequireSecondPersonAsync"/>.</param>
    /// <param name="approverId">The person approving.</param>
    /// <param name="makerIds">The makers of the item.</param>
    /// <returns>The verdict of <see cref="ApprovalRule"/>.</returns>
    ApprovalVerdict Judge(bool requireSecondPerson, Guid approverId, IEnumerable<Guid> makerIds);
}

/// <summary>Extension helpers that treat a missing policy as the strict default (a second person is required).</summary>
public static class ApprovalPolicyExtensions
{
    /// <summary>Reads the setting through the policy, or "required" when no policy is wired.</summary>
    /// <param name="policy">The policy, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when a second person is required.</returns>
    public static Task<bool> RequireSecondPersonOrStrictAsync(this IApprovalPolicy? policy, Guid tenantId, CancellationToken cancellationToken) =>
        policy is null ? Task.FromResult(true) : policy.RequireSecondPersonAsync(tenantId, cancellationToken);

    /// <summary>Judges through the policy, or with the pure rule alone (and no marking) when no policy is wired.</summary>
    /// <param name="policy">The policy, or null.</param>
    /// <param name="requireSecondPerson">The setting.</param>
    /// <param name="approverId">The approver.</param>
    /// <param name="makerIds">The makers.</param>
    /// <returns>The verdict.</returns>
    public static ApprovalVerdict JudgeOrStrict(this IApprovalPolicy? policy, bool requireSecondPerson, Guid approverId, IEnumerable<Guid> makerIds) =>
        policy is null ? ApprovalRule.Evaluate(approverId, makerIds, requireSecondPerson) : policy.Judge(requireSecondPerson, approverId, makerIds);
}

/// <summary>Implements <see cref="IApprovalPolicy"/> over the store and the request's self-approval note.</summary>
public sealed class ApprovalPolicy : IApprovalPolicy
{
    private readonly IApprovalSettingsStore _store;
    private readonly SelfApprovalNote _note;
    private readonly ILogger<ApprovalPolicy> _logger;

    /// <summary>Creates the policy.</summary>
    /// <param name="store">The setting store.</param>
    /// <param name="note">The scoped note a self-approval marks.</param>
    /// <param name="logger">Logs a self-approval (ids are not known here; the audit record carries them).</param>
    public ApprovalPolicy(IApprovalSettingsStore store, SelfApprovalNote note, ILogger<ApprovalPolicy> logger)
    {
        _store = store;
        _note = note;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>Steps: read the tenant's row (tenant-keyed in SQL); no row means "required" (fail closed), otherwise the stored value.</remarks>
    public async Task<bool> RequireSecondPersonAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await _store.FindAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return row?.RequireSecondPerson ?? true;
    }

    /// <inheritdoc />
    /// <remarks>Steps: apply the pure rule; when the answer is SelfApproved mark the request's note (the host puts the "selfApproved" attribute on the audit record) and log it.</remarks>
    public ApprovalVerdict Judge(bool requireSecondPerson, Guid approverId, IEnumerable<Guid> makerIds)
    {
        var verdict = ApprovalRule.Evaluate(approverId, makerIds, requireSecondPerson);
        if (verdict == ApprovalVerdict.SelfApproved)
        {
            _note.Mark();
            _logger.LogInformation("Approvals: an approval was given by its own maker (the tenant does not require a second person); the audit record is marked self-approved.");
        }

        return verdict;
    }
}

/// <summary>Reads and changes the tenant's "Require a second person" setting.</summary>
public interface ITenantApprovalSettingsService
{
    /// <summary>Reads the setting.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The setting (required when the tenant has no row).</returns>
    Task<TenantApprovalSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Changes the setting.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="requireSecondPerson">The new value.</param>
    /// <param name="actorUserId">The tenant Admin.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The stored setting.</returns>
    Task<TenantApprovalSettings> SetAsync(Guid tenantId, bool requireSecondPerson, Guid actorUserId, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="ITenantApprovalSettingsService"/>. The caller's tenant-Admin right is checked by the host before this is called.</summary>
public sealed class TenantApprovalSettingsService : ITenantApprovalSettingsService
{
    private readonly IApprovalSettingsStore _store;
    private readonly ILogger<TenantApprovalSettingsService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence.</param>
    /// <param name="logger">Records changes.</param>
    public TenantApprovalSettingsService(IApprovalSettingsStore store, ILogger<TenantApprovalSettingsService> logger)
    {
        _store = store;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>Steps: read the tenant's row; no row is reported as "required" with no change date.</remarks>
    public async Task<TenantApprovalSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await _store.FindAsync(tenantId, cancellationToken).ConfigureAwait(false) ?? new TenantApprovalSettings(true, null, null);

    /// <inheritdoc />
    /// <remarks>Steps: upsert the tenant's row with the acting user; log tenant, value and actor (the audit record is written by the audited endpoint); return the stored row.</remarks>
    public async Task<TenantApprovalSettings> SetAsync(Guid tenantId, bool requireSecondPerson, Guid actorUserId, CancellationToken cancellationToken)
    {
        await _store.UpsertAsync(tenantId, requireSecondPerson, actorUserId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Approvals: tenant {TenantId} set 'Require a second person' to {Value} by {UserId}.", tenantId, requireSecondPerson, actorUserId);
        return await GetAsync(tenantId, cancellationToken).ConfigureAwait(false);
    }
}
