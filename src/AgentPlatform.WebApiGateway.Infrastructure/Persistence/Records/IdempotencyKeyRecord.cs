// File: IdempotencyKeyRecord.cs
// EF Core-mapped persistence shape for execution.IdempotencyKeys (this component's own migration
// script 0013_Execution_IdempotencyKeys.sql). Carries TenantId directly, so - like
// WorkflowRunRecord - it implements IHasTenant and is protected by the Multi-Tenancy library's
// global query filter directly, not transitively.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>execution.IdempotencyKeys</c>.</summary>
public sealed class IdempotencyKeyRecord : IHasTenant
{
    /// <summary>Part of the composite primary key: the owning tenant.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>Part of the composite primary key: the endpoint discriminator.</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>Part of the composite primary key: the caller-supplied idempotency key.</summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>SHA-256 of the request body that produced the recorded response.</summary>
    public byte[] RequestBodyHash { get; set; } = Array.Empty<byte>();

    /// <summary>The HTTP status code the original attempt produced.</summary>
    public int ResponseStatusCode { get; set; }

    /// <summary>The JSON response body the original attempt produced, if any.</summary>
    public string? ResponseBodyJson { get; set; }

    /// <summary>When this record was created, UTC.</summary>
    public DateTime CreatedAt { get; set; }
}
