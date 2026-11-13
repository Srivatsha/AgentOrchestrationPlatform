// File: TestServiceFactory.cs
// Shared helper building a real, fully-wired ApprovalTaskService (real EfApprovalTaskStore/
// EfAssigneeResolutionService/ApprovalAuthorizationService/InMemoryWorkflowEventPublisher) over a
// caller-supplied ApprovalsHitlDbContext - used by every Integration/ test file that exercises the
// public IApprovalTaskService contract end to end against the real database, so the wiring logic
// isn't duplicated per test file.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

/// <summary>Builds a real <see cref="ApprovalTaskService"/> stack for integration tests.</summary>
public static class TestServiceFactory
{
    /// <summary>
    /// Builds a real <see cref="ApprovalTaskService"/> over <paramref name="db"/>, with a no-op
    /// notification dispatcher (this factory is for ResolveAsync-focused tests; CreateAsync/
    /// notification-fan-out tests build their own stack directly, see
    /// ConcurrentResolveIntegrationTests.cs) and a fresh, real
    /// <see cref="InMemoryWorkflowEventPublisher"/> per call.
    /// </summary>
    /// <param name="db">The tenant-scoped context to build the service over.</param>
    public static ApprovalTaskService BuildRealService(ApprovalsHitlDbContext db)
    {
        var store = new EfApprovalTaskStore(db);
        var assigneeResolver = new EfAssigneeResolutionService(db);
        var authorizationService = new ApprovalAuthorizationService(assigneeResolver, Options.Create(new ApprovalsHitlOptions()));
        var eventPublisher = new InMemoryWorkflowEventPublisher(TimeProvider.System);

        return new ApprovalTaskService(store, new NoOpDispatcher(), authorizationService, eventPublisher, new FakeApprovalProjectAccess(), TimeProvider.System, NullLogger<ApprovalTaskService>.Instance);
    }

    /// <summary>No-op <see cref="INotificationDispatcher"/> for tests that don't exercise notification fan-out.</summary>
    private sealed class NoOpDispatcher : INotificationDispatcher
    {
        /// <inheritdoc />
        public Task DispatchAsync(ApprovalTask task, Guid tenantId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
