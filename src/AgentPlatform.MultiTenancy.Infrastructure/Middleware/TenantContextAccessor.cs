// File: TenantContextAccessor.cs
// The concrete, middleware-populated implementation of ITenantContextAccessor. It is registered
// scoped (one instance per request/orchestration scope) so that TenantResolutionMiddleware's
// SetCurrent call and every downstream consumer's Current read within the same scope see the
// same resolved tenant. SetCurrent is internal, not part of the public ITenantContextAccessor
// contract, so the only code able to populate the ambient tenant is this assembly's own
// middleware - per component-technical-specification.md §12's DIP note, nothing outside this
// one composition-root piece reads claims or sets tenant identity directly.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Infrastructure.Middleware;

/// <summary>
/// Scoped, middleware-populated implementation of <see cref="ITenantContextAccessor"/>.
/// </summary>
public sealed class TenantContextAccessor : ITenantContextAccessor
{
    private TenantId? _current;

    /// <inheritdoc />
    public TenantId Current => _current ?? throw new TenantContextNotSetException();

    /// <summary>Whether <see cref="SetCurrent"/> has already populated this scope's tenant.</summary>
    internal bool IsResolved => _current is not null;

    /// <summary>
    /// Populates the ambient tenant for this request/scope. Called exactly once, by
    /// <see cref="TenantResolutionMiddleware"/>, after a resolution strategy succeeds.
    /// </summary>
    /// <param name="tenantId">The resolved tenant for this scope.</param>
    /// <exception cref="InvalidOperationException">Thrown if called more than once for the same
    /// scope - a scope's resolved tenant must never change mid-request, since every read of
    /// <see cref="Current"/> across the request must agree.</exception>
    internal void SetCurrent(TenantId tenantId)
    {
        if (_current is not null)
        {
            throw new InvalidOperationException(
                "TenantContextAccessor.SetCurrent was called more than once for the same scope. " +
                "The resolved tenant for a request must never change mid-request.");
        }

        _current = tenantId;
    }
}
