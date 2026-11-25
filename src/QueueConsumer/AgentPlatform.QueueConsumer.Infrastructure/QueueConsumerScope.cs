// File: QueueConsumerScope.cs
// The IQueueConsumerScope implementation: runs queue operations as the queue-consumer SERVICE principal inside one tenant, with no HTTP request around it.
//   * The tenant is made ambient through ITenantScopeRunner with a tenant the CALLER derived server-side (the trigger's workflow, or the item's queue), never one a request supplied.
//   * The work runs in a FRESH DI scope created inside the tenant scope. Tenant-filtered DbContexts fix their model on first use, so a context built before the tenant was set would
//     apply the wrong filter; a scope created after it is correct by construction (the same reason TriggeredRunStarter does it).
//   * The Queues context's ambient caller is set to the service account id. EfQueueConsumer then asks the user checker (false: a service id is not a user) and the service checker
//     for svc.queues.consume (the database service permission set, active account only). The account holds no persona, and a user cannot hold the svc. permission.
// SetCurrent is once per logical flow and must run inside the async lambda (AsyncLocal changes made in a callee do not leak to the caller), so every call here starts clean.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Infrastructure.Context;
using Microsoft.Extensions.DependencyInjection;

using MultiTenancyIds = AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.QueueConsumer.Infrastructure;

/// <summary>Runs work as the queue consumer inside one tenant.</summary>
public sealed class QueueConsumerScope : IQueueConsumerScope
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ITenantScopeRunner _tenantScope;

    /// <summary>Creates the scope runner.</summary>
    /// <param name="scopes">Creates the fresh DI scope.</param>
    /// <param name="tenantScope">Makes the tenant ambient for the work.</param>
    public QueueConsumerScope(IServiceScopeFactory scopes, ITenantScopeRunner tenantScope)
    {
        _scopes = scopes;
        _tenantScope = tenantScope;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Make the tenant ambient (bounded: restored when the work ends).
    /// 2. Create a fresh DI scope and set the consumer service account as the ambient caller of the Queues services.
    /// 3. Resolve the consumer services in that scope and run the work with them.
    /// </remarks>
    public Task<T> RunAsync<T>(Guid tenantId, Func<QueueConsumerServices, Task<T>> work, CancellationToken cancellationToken) =>
        _tenantScope.RunAsync(new MultiTenancyIds.TenantId(tenantId), async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var scope = _scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<CallerContextAccessor>().SetCurrent(QueueConsumerAccount.Id);
            var services = new QueueConsumerServices(
                scope.ServiceProvider.GetRequiredService<IQueueConsumer>(),
                scope.ServiceProvider.GetRequiredService<IQueueConsumerOperations>());
            return await work(services).ConfigureAwait(false);
        });
}
