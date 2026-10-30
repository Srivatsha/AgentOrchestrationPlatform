// File: FakePersonaAssignmentStore.cs
// Configurable IPersonaAssignmentStore test double for PersonaAssignmentService's own unit tests -
// proves the Application-layer check-order/outcome-mapping logic in isolation from EF Core. The
// real atomic/locking behavior is proven for real against the live database in
// Integration/LastAdminGuardIntegrationTests.cs (EfPersonaAssignmentStore).

namespace AgentPlatform.IdentityAccess.Tests.Fakes;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

public sealed class FakePersonaAssignmentStore : IPersonaAssignmentStore
{
    public List<(Guid TenantId, Guid UserId, Guid RoleId)> Assigned { get; } = new();

    public List<(Guid TenantId, Guid UserId, Guid RoleId)> RevokeAttempts { get; } = new();

    public PersonaRevokeOutcome RevokeResultToReturn { get; set; } = PersonaRevokeOutcome.Revoked;

    public Task AssignAsync(Guid tenantId, Guid userId, Guid roleId)
    {
        Assigned.Add((tenantId, userId, roleId));
        return Task.CompletedTask;
    }

    public Task<PersonaRevokeOutcome> RevokeAsync(Guid tenantId, Guid userId, Guid roleId)
    {
        RevokeAttempts.Add((tenantId, userId, roleId));
        return Task.FromResult(RevokeResultToReturn);
    }
}
