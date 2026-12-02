// File: CapabilityModels.cs
// build-capabilities-17a. The shapes an agent version uses to declare capabilities, and the facts the declaration check needs about a connection. A declaration holds
// names and ids only: a capability key, the fixed connection, the allowed connector operation keys and (optionally) the NAME of a Credential asset. Never a value.

namespace AgentPlatform.AgentCatalog.Application.Models;

/// <summary>One capability an agent version may use ("may use Browser on Vendor Portal").</summary>
/// <param name="CapabilityKey">A registered capability key (browser, sql, calculate).</param>
/// <param name="ConnectionId">The one fixed connection; null only for a capability that needs none (calculate).</param>
/// <param name="AllowedOperations">The connector operation keys the version may use; at least one, each an operation of the capability and Available.</param>
/// <param name="SecureTextAssetName">Optional: the NAME of a Credential asset the builder fixes for typing a login (browser only; never chosen by the model, never a value).</param>
public sealed record CapabilityDeclaration(
    string CapabilityKey,
    Guid? ConnectionId,
    IReadOnlyList<string> AllowedOperations,
    string? SecureTextAssetName = null)
{
    /// <summary>True when this declaration makes the version need a second person to publish (a write operation or secure text). Set by the store from the saved row, which derives it from ref.CapabilityOperations.IsWrite; declarations built by callers leave it false and the services decide with <see cref="AgentPlatform.AgentCatalog.Domain.Rules.CapabilityRegistry.RequiresChecker"/> over the loaded list.</summary>
    public bool RequiresChecker { get; init; }
}

/// <summary>What the declaration check learns about a connection, in the caller's tenant only.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="EngineType">The definition's engine type (Browser, Relational, HttpApi, Mailbox, ...).</param>
/// <param name="IsActive">True when the connection is not archived and has an Active revision.</param>
public sealed record CapabilityConnectionFacts(Guid ConnectionId, string EngineType, bool IsActive);

/// <summary>Reads connection facts for capability declarations.</summary>
public interface ICapabilityConnectionReader
{
    /// <summary>Reads the facts of the connections that exist in the tenant; a missing or foreign id is simply absent from the result.</summary>
    /// <param name="tenantId">The caller's tenant (from the validated caller).</param>
    /// <param name="connectionIds">The connection ids named by the declarations.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The facts of the connections found in the tenant.</returns>
    Task<IReadOnlyList<CapabilityConnectionFacts>> GetAsync(Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken);
}

/// <summary>One entry of GET /api/v1/capability-types.</summary>
/// <param name="Key">The capability key.</param>
/// <param name="Name">The display name.</param>
/// <param name="Description">What it lets an agent do.</param>
/// <param name="Engine">The engine type a connection must have, or null when the capability uses no connection.</param>
/// <param name="RequiresConnection">True when a declaration must name a connection.</param>
/// <param name="SupportsSecureText">True when a Credential asset name may be fixed for typing a login.</param>
/// <param name="IsAvailable">True when the platform has a run-time adapter for it; false means it is listed but cannot be declared.</param>
/// <param name="Operations">The operations with their class.</param>
public sealed record CapabilityTypeInfo(
    string Key,
    string Name,
    string Description,
    string? Engine,
    bool RequiresConnection,
    bool SupportsSecureText,
    bool IsAvailable,
    IReadOnlyList<CapabilityOperationInfo> Operations);

/// <summary>One operation of a capability type.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="Name">The display name.</param>
/// <param name="SideEffect">"Read" or "Write".</param>
/// <param name="Description">A short description of the action.</param>
/// <param name="IsEnabled">False means new declarations of the operation are refused.</param>
public sealed record CapabilityOperationInfo(string Key, string Name, string SideEffect, string Description, bool IsEnabled);

/// <summary>Reads the capability list (types and operations) from ref.CapabilityCodes and ref.CapabilityOperations. This is the one seam the declaration check, the maker-checker decision and the listing route share.</summary>
public interface ICapabilityCatalogReader
{
    /// <summary>Gets the capability list. Implementations cache it per process and refresh it on a short interval, so callers may call this once per request without a per-request query.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The list; never null. When the list cannot be read the call throws, so callers fail closed.</returns>
    Task<AgentPlatform.AgentCatalog.Domain.Rules.CapabilityCatalog> GetAsync(CancellationToken cancellationToken);
}
