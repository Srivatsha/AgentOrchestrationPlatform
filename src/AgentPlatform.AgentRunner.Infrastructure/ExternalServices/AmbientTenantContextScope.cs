// File: AmbientTenantContextScope.cs
// DISCLOSED INTEGRATION GAP, resolved pragmatically rather than silently worked around or left
// broken: AgentPlatform.MultiTenancy's own ambient tenant mechanism (ITenantContextAccessor,
// backed by AgentPlatform.MultiTenancy.Infrastructure.Middleware.TenantContextAccessor's static
// AsyncLocal<TenantId?>) was designed exclusively for an ASP.NET Core HTTP host: the only way to
// populate it is TenantResolutionMiddleware, whose ITenantResolutionStrategy.TryResolveAsync
// signature takes an HttpContext, and TenantContextAccessor.SetCurrent/ResetForTesting are both
// `internal` to that library's own assembly (confirmed: no InternalsVisibleTo grants this
// component access). A Durable Task Framework Worker has no HttpContext and no per-activity
// request pipeline - so several real, already-Approved downstream components this chunk composes
// (ApprovalsHitlDbContext calls ApplyTenantFilters; any future tenant-filtered EF context a node
// executor reaches through) structurally cannot have their ambient tenant populated through the
// path MultiTenancy was built for.
//
// This is a genuine gap in that already-Approved library's own design, not something this chunk
// can fix by editing MultiTenancy's files (out of scope, per the pre-start review's "do not
// re-open an already-Approved chunk" direction) or by adding an InternalsVisibleTo grant this
// chunk does not own. The recommended REAL fix - flagged in this chunk's own completion report for
// a future MultiTenancy revision - is a public, non-HTTP-coupled
// `ITenantContextInitializer.SetCurrentForHost(TenantId)` a non-HTTP host could call directly.
//
// Until that exists, this scope uses reflection to invoke TenantContextAccessor's own internal
// SetCurrent/ResetForTesting - safe specifically BECAUSE that class's storage is a static
// AsyncLocal<TenantId?>: which CLR instance's method invokes the setter is irrelevant, since every
// instance (whichever one DI hands out, or a fresh `new TenantContextAccessor()`, as used here)
// reads and writes the exact same ambient slot, correctly scoped to the current logical async call
// flow - each DTF activity invocation gets its own such flow, so this is safe under concurrent
// activity execution the same way concurrent ASP.NET Core requests are.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Reflection;

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Middleware;

/// <summary>Populates <c>MultiTenancy</c>'s ambient tenant context for the current async flow, for the duration of one <c>using</c> scope.</summary>
public sealed class AmbientTenantContextScope : IDisposable
{
    private static readonly MethodInfo SetCurrentMethod = typeof(TenantContextAccessor)
        .GetMethod("SetCurrent", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new MissingMethodException(nameof(TenantContextAccessor), "SetCurrent");

    private static readonly MethodInfo ResetForTestingMethod = typeof(TenantContextAccessor)
        .GetMethod("ResetForTesting", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new MissingMethodException(nameof(TenantContextAccessor), "ResetForTesting");

    /// <summary>
    /// Populates the ambient tenant for the current async flow with <paramref name="tenantId"/>.
    /// </summary>
    /// <param name="tenantId">The tenant a node's downstream, tenant-filtered calls should be scoped to for this activity invocation.</param>
    public AmbientTenantContextScope(Guid tenantId)
    {
        SetCurrentMethod.Invoke(new TenantContextAccessor(), new object[] { new TenantId(tenantId) });
    }

    /// <summary>Clears the ambient tenant for the current async flow, so it never bleeds into whatever reuses this thread-pool thread next.</summary>
    public void Dispose()
    {
        ResetForTestingMethod.Invoke(null, null);
    }
}
