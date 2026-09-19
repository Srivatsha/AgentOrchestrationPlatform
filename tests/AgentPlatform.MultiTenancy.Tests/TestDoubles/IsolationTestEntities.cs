// File: IsolationTestEntities.cs
// Three deliberately differently-shaped IHasTenant entities (mirroring the real platform's
// WorkflowDefinitions/RunHistory/CredentialLeases in spirit, not by exact column) plus one
// non-tenant-scoped reference entity, used only by TenantIsolationTests. The point of having
// three IHasTenant shapes, not one, is to prove ApplyTenantFilters/ValidateTenantFiltersApplied
// work generically over whatever the model contains (via reflection over IHasTenant), not
// because of something specific to a single hardcoded entity - this chunk's Definition of Done
// requires the isolation test run "against every entity implementing IHasTenant, not a sample."
// The real tenancy.* schema (build-data-model-migrations, running concurrently) was not yet
// present in the shared database when this test suite was written; see
// TenantQuotaServiceRealSchemaTests for the test that targets the real tenancy.TenantQuotas
// table once that schema exists.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Tests.TestDoubles;

/// <summary>Stand-in for a tenant-scoped workflow definition row.</summary>
public sealed class TestWorkflowDefinition : IHasTenant
{
    /// <summary>Surrogate primary key.</summary>
    public Guid Id { get; set; }

    /// <inheritdoc />
    public TenantId TenantId { get; set; }

    /// <summary>An arbitrary payload column, unrelated to tenancy, to prove only TenantId drives filtering.</summary>
    public string Name { get; set; } = string.Empty;
}

/// <summary>Stand-in for a tenant-scoped run-history row.</summary>
public sealed class TestRunHistory : IHasTenant
{
    /// <summary>Surrogate primary key.</summary>
    public Guid Id { get; set; }

    /// <inheritdoc />
    public TenantId TenantId { get; set; }

    /// <summary>An arbitrary payload column.</summary>
    public string Status { get; set; } = string.Empty;
}

/// <summary>Stand-in for a tenant-scoped credential lease row.</summary>
public sealed class TestCredentialLease : IHasTenant
{
    /// <summary>Surrogate primary key.</summary>
    public Guid Id { get; set; }

    /// <inheritdoc />
    public TenantId TenantId { get; set; }

    /// <summary>An arbitrary payload column.</summary>
    public string Scope { get; set; } = string.Empty;
}

/// <summary>
/// A deliberately non-tenant-scoped reference row (mirrors a real <c>ref.*</c> lookup table),
/// used to prove <c>ApplyTenantFilters</c> correctly skips entities that do not implement
/// <see cref="IHasTenant"/> rather than filtering everything in the model indiscriminately.
/// </summary>
public sealed class TestGlobalRefValue
{
    /// <summary>Surrogate primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>An arbitrary payload column.</summary>
    public string Code { get; set; } = string.Empty;
}
