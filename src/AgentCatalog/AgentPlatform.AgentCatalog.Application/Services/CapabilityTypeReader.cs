// File: CapabilityTypeReader.cs
// build-capabilities-17a. The read side of the capability registry for GET /api/v1/capability-types: keys, names, engines, operations with their Read or Write class, and
// descriptions. It reads code only (no database, no tenant data), so it cannot leak anything about a tenant; the route's own policy (agents.view) still applies.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Lists the capability types the platform offers.</summary>
public interface ICapabilityTypeReader
{
    /// <summary>Lists every registered capability type in display order.</summary>
    /// <returns>The capability types with their operations.</returns>
    IReadOnlyList<CapabilityTypeInfo> List();
}

/// <summary>Maps the code registry to the read model.</summary>
public sealed class CapabilityTypeReader : ICapabilityTypeReader
{
    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Take each registered capability in order.
    /// 2. Map its operations to Read or Write.
    /// </remarks>
    public IReadOnlyList<CapabilityTypeInfo> List() =>
        CapabilityRegistry.All
            .Select(c => new CapabilityTypeInfo(
                c.Key, c.DisplayName, c.Description, c.EngineType, c.RequiresConnection, c.SupportsSecureText,
                c.Operations.Select(o => new CapabilityOperationInfo(o.Key, o.IsWrite ? "Write" : "Read", o.Description)).ToArray()))
            .ToArray();
}
