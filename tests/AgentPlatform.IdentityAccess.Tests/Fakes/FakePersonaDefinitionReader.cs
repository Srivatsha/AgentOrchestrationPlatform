// File: FakePersonaDefinitionReader.cs
// Configurable IPersonaDefinitionReader test double - used both by PersonaCatalog's own unit tests
// and PersonaAssignmentService.ListAssignedAsync's unit tests. The real query behavior is proven for
// real against the live database in Integration/ (EfPersonaDefinitionReader,
// EfPermissionCheckerIntegrationTests).

namespace AgentPlatform.IdentityAccess.Tests.Fakes;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

public sealed class FakePersonaDefinitionReader : IPersonaDefinitionReader
{
    public List<Persona> AllPersonas { get; set; } = new();

    public List<Persona> AssignedPersonas { get; set; } = new();

    public bool HasPermissionResultToReturn { get; set; }

    public Task<IReadOnlyList<Persona>> ListAllPersonasAsync() =>
        Task.FromResult<IReadOnlyList<Persona>>(AllPersonas);

    public Task<IReadOnlyList<Persona>> ListPersonasForUserAsync(Guid tenantId, Guid userId) =>
        Task.FromResult<IReadOnlyList<Persona>>(AssignedPersonas);

    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        Task.FromResult(HasPermissionResultToReturn);
}
