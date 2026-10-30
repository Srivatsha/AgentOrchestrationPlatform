// File: PersonaCatalogTests.cs
// Unit test for the concrete PersonaCatalog - proves it delegates to the tenant-agnostic
// ListAllPersonasAsync regardless of the tenantId passed, per PersonaCatalog.cs's own documented
// judgment call.

namespace AgentPlatform.IdentityAccess.Tests.Services;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Application.Services;
using AgentPlatform.IdentityAccess.Tests.Fakes;

using Xunit;

public sealed class PersonaCatalogTests
{
    [Fact]
    public async Task ListPersonasAsync_ReturnsTheFullCatalog_RegardlessOfTenantIdPassed()
    {
        var reader = new FakePersonaDefinitionReader
        {
            AllPersonas = new()
            {
                new Persona(Guid.NewGuid(), "Admin", new[] { "runs.view", "personas.manage" }),
                new Persona(Guid.NewGuid(), "Viewer", new[] { "runs.view" }),
            },
        };
        var sut = new PersonaCatalog(reader);

        var personasForTenantA = await sut.ListPersonasAsync(Guid.NewGuid());
        var personasForTenantB = await sut.ListPersonasAsync(Guid.NewGuid());

        Assert.Equal(2, personasForTenantA.Count);
        Assert.Equal(personasForTenantA, personasForTenantB);
    }
}
