// File: AssetRecord.cs
// The EF Core-mapped persistence shape for assets.Assets - deliberately a separate type from
// Domain's Asset entity (not a re-use of it), because this record implements
// AgentPlatform.MultiTenancy.Domain.Interfaces.IHasTenant (carrying a real
// MultiTenancy.Domain.ValueObjects.TenantId), which Domain itself must never reference per the
// Project structure convention's zero-ProjectReference rule for Domain. This table carries its own
// TenantId column directly (data-model-specification.md §4.1's 2026-10-02-corrected DDL), so -
// exactly like build-projects-service's ProjectRecord - this is the one record type in this
// component's schema TenantQueryFilterExtensions.ApplyTenantFilters' reflection scan finds and
// protects with a real global query filter.
//
// Two credential columns, never one encoded string - CredentialTargetType/CredentialScopeName -
// per this chunk's Do-not list and the corrected DDL's own comment: "the only value columns for
// [Credential] are CredentialTargetType/CredentialScopeName." No column here is capable of holding
// a raw secret value.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.AssetsService.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>assets.Assets</c>.</summary>
public sealed class AssetRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid AssetId { get; set; }

    /// <summary>The owning tenant - the real Multi-Tenancy library's value type, which is what
    /// makes this record subject to <c>ApplyTenantFilters</c>' global query filter.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>The owning project, or <see langword="null"/> for a tenant-level default.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>The asset's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The <c>ref.AssetTypeCodes.AssetTypeId</c> this row is stored as.</summary>
    public byte AssetTypeId { get; set; }

    /// <summary>Populated iff <c>AssetTypeId</c> is <c>Text</c>.</summary>
    public string? TextValue { get; set; }

    /// <summary>Populated iff <c>AssetTypeId</c> is <c>Integer</c>.</summary>
    public long? IntegerValue { get; set; }

    /// <summary>Populated iff <c>AssetTypeId</c> is <c>Bool</c>.</summary>
    public bool? BoolValue { get; set; }

    /// <summary>Populated (as raw JSON text) iff <c>AssetTypeId</c> is <c>Json</c>.</summary>
    public string? JsonValue { get; set; }

    /// <summary>Populated together with <see cref="CredentialScopeName"/> iff <c>AssetTypeId</c> is <c>Credential</c>. Never a secret value.</summary>
    public string? CredentialTargetType { get; set; }

    /// <summary>Populated together with <see cref="CredentialTargetType"/> iff <c>AssetTypeId</c> is <c>Credential</c>. Never a secret value.</summary>
    public string? CredentialScopeName { get; set; }

    /// <summary>The kind of a Credential asset (build-project-connections D5): UsernamePassword, Microsoft365App, ApiCredential, or null (not stated); always null for other types (a CHECK constraint says so). Never a secret.</summary>
    public string? CredentialKind { get; set; }

    /// <summary>True for a secret Text asset (build-asset-secrets): write-only, never selected into a read model.</summary>
    public bool IsSecret { get; set; }

    /// <summary>Creation timestamp, UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Last-write timestamp, UTC.</summary>
    public DateTime UpdatedAt { get; set; }
}
