// File: IHasTenant.cs
// Marker/contract interface every tenant-scoped entity across every service implements. It
// lives in Domain (not Application) because it is a shape entities themselves declare - the
// same reason WorkflowVersion or CredentialScope would live in a Domain layer - rather than a
// port a use-case calls through. TenantQueryFilterExtensions.ApplyTenantFilters (Infrastructure)
// walks a DbContext's model at startup and adds a global query filter to every CLR type that
// implements this interface, which is what turns "every tenant-scoped table carries a TenantId"
// (data-model-specification.md §6) into an enforced isolation guarantee rather than a
// convention someone can forget.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Domain.Interfaces;

/// <summary>
/// Implemented by every entity type that is scoped to a single tenant. Any EF Core entity
/// implementing this interface is automatically subject to the global tenant query filter
/// applied by <c>TenantQueryFilterExtensions.ApplyTenantFilters</c>.
/// </summary>
public interface IHasTenant
{
    /// <summary>The tenant this row belongs to. Set once at creation; never reassigned.</summary>
    TenantId TenantId { get; }
}
