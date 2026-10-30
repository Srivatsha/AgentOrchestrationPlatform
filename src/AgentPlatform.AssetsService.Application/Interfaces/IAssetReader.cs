// File: IAssetReader.cs
// The literal public contract from component-technical-specification.md §17's "Core contracts"
// block, reproduced signature-for-signature (including its exact XML doc text) - the only asset
// capability a workflow node depends on at execution time (SRP: separate from IAssetWriter's
// management capability). GetCredentialAsync's shape reflects the **2026-10-02 correction** in
// §17's Responsibility section: it builds a CredentialScope from the asset's own stored
// (TargetType, ScopeName) pair and delegates entirely to this chunk's own ICredentialBrokerClient -
// it never pre-validates the pair against any catalog of its own (none exists; see that
// correction), and the runId parameter is not optional decoration - it is what the Broker's own
// IPolicyEvaluator needs to evaluate the request against the calling run's workflow version.

namespace AgentPlatform.AssetsService.Application.Interfaces;

using System.Text.Json;

using AgentPlatform.AssetsService.Application.Models;

/// <summary>Runtime asset lookup. The only asset capability a workflow node depends on.</summary>
public interface IAssetReader
{
    /// <remarks>
    /// Steps:
    /// 1. Look up by (TenantId, ProjectId, Name) first; if ProjectId was
    ///    supplied and no project-level row exists, fall back to
    ///    (TenantId, ProjectId = null, Name) — the tenant-level default.
    /// 2. If no row exists at either scope, throw AssetNotFoundException
    ///    — never return a default value silently.
    /// 3. If the row's AssetType doesn't match the requested getter,
    ///    throw AssetTypeMismatchException naming both the stored and
    ///    requested type.
    /// </remarks>
    Task<string> GetTextAsync(string name, Guid? projectId);

    /// <inheritdoc cref="GetTextAsync" />
    Task<long> GetIntegerAsync(string name, Guid? projectId);

    /// <inheritdoc cref="GetTextAsync" />
    Task<bool> GetBoolAsync(string name, Guid? projectId);

    /// <inheritdoc cref="GetTextAsync" />
    Task<JsonDocument> GetJsonAsync(string name, Guid? projectId);

    /// <remarks>Builds a CredentialScope from this asset's stored
    /// (TargetType, ScopeName) pair and delegates entirely to
    /// ICredentialBrokerClient.RequestAsync — this method itself never
    /// touches a secret value, and never validates the pair against any
    /// catalog of its own: whether the pair is actually authorized for
    /// runId's workflow version is the Broker's own IPolicyEvaluator's
    /// call to make, at request time, not this service's.</remarks>
    Task<CredentialLease> GetCredentialAsync(string name, Guid? projectId, Guid runId);
}
