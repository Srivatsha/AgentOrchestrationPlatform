// File: RunQuotaExceededException.cs
// Backs component-technical-specification.md §3's StartRunAsync Step 2: "Check the tenant's
// active-run quota via IMultiTenancyQuota; reject with 429 if exceeded." Mapped to HTTP 429 Too
// Many Requests at the Api layer (Controllers/RunsController.cs), never a generic 400/500 - the
// caller needs to distinguish "your quota is full, retry later" from "your request was malformed."

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>Thrown when a tenant's active-run quota is already exhausted.</summary>
public sealed class RunQuotaExceededException : Exception
{
    /// <summary>The tenant whose quota was exceeded, for logging.</summary>
    public string TenantId { get; }

    /// <summary>
    /// Creates the exception for the given tenant.
    /// </summary>
    /// <param name="tenantId">The tenant whose active-run quota is exhausted.</param>
    public RunQuotaExceededException(string tenantId)
        : base($"Tenant '{tenantId}' has reached its active-run quota.")
    {
        TenantId = tenantId;
    }
}
