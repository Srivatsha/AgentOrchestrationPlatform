// File: TenantIdConverter.cs
// EF Core has no built-in knowledge of the TenantId value object, so every test entity's
// TenantId column needs this conversion to/from the underlying Guid. Kept as its own small file
// since a real consuming service would need an equivalent converter for its own entities, and
// this is the reference shape for that.

using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Tests.TestDoubles;

/// <summary>
/// EF Core value converter between <see cref="TenantId"/> and its underlying <see cref="Guid"/>.
/// </summary>
public sealed class TenantIdConverter : ValueConverter<TenantId, Guid>
{
    /// <summary>Shared, stateless instance for reuse across entity configurations.</summary>
    public static readonly TenantIdConverter Instance = new();

    /// <summary>
    /// Creates the converter with the to-provider/from-provider expressions.
    /// </summary>
    public TenantIdConverter()
        : base(tenantId => tenantId.Value, guid => new TenantId(guid))
    {
    }
}
