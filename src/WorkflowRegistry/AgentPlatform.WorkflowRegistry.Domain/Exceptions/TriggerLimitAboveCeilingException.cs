// File: TriggerLimitAboveCeilingException.cs
// Thrown when a Queue trigger asks for more concurrent runs than the tenant allows (tenancy.TenantQuotas.MaxQueueTriggerConcurrency). An ArgumentException, so the
// route answers 400 like any other bad value, but a distinct type so the audit row can carry the fixed reason LIMIT_ABOVE_CEILING without matching on message text.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>The requested concurrency limit is above the tenant's ceiling.</summary>
public sealed class TriggerLimitAboveCeilingException : ArgumentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="limit">The limit that was asked for.</param>
    /// <param name="ceiling">The tenant's ceiling.</param>
    public TriggerLimitAboveCeilingException(int limit, int ceiling)
        : base($"maxConcurrency {limit} is above this tenant's ceiling of {ceiling} concurrent runs per queue trigger.", "maxConcurrency")
    {
    }
}
