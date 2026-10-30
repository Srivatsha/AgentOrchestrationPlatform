// File: PersonaAssignmentServiceTests.cs
// Unit tests for the concrete PersonaAssignmentService, isolated from EF Core via
// FakePersonaAssignmentStore/FakePersonaDefinitionReader/FakePermissionChecker. THE key proof here
// (mirrored for real against a live database in Integration/PersonaAssignmentAuthorizationIntegrationTests.cs)
// is component-technical-specification.md §18's Security checklist: an unauthorized caller is
// rejected server-side, and the store is never mutated.

namespace AgentPlatform.IdentityAccess.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Application.Services;
using AgentPlatform.IdentityAccess.Domain.Exceptions;
using AgentPlatform.IdentityAccess.Tests.Fakes;

using Xunit;

public sealed class PersonaAssignmentServiceTests
{
    private readonly FakePersonaAssignmentStore _assignmentStore = new();
    private readonly FakePersonaDefinitionReader _definitionReader = new();
    private readonly FakePermissionChecker _permissionChecker = new();
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _callerId = Guid.NewGuid();
    private readonly Guid _targetUserId = Guid.NewGuid();
    private readonly Guid _personaRoleId = Guid.NewGuid();

    private PersonaAssignmentService CreateSut() => new(
        _assignmentStore,
        _definitionReader,
        _permissionChecker,
        new FixedCallerContextAccessor(_callerId),
        NullLogger<PersonaAssignmentService>.Instance);

    [Fact]
    public async Task AssignAsync_UnauthorizedCaller_ThrowsPersonaAuthorizationException_AndNeverMutatesTheStore()
    {
        _permissionChecker.GrantAll = false;
        var sut = CreateSut();

        var ex = await Assert.ThrowsAsync<PersonaAuthorizationException>(
            () => sut.AssignAsync(_tenantId, _targetUserId, _personaRoleId));

        Assert.Equal(_tenantId, ex.TenantId);
        Assert.Equal(_callerId, ex.CallerId);
        Assert.Empty(_assignmentStore.Assigned);
    }

    [Fact]
    public async Task AssignAsync_AuthorizedCaller_CallsStore_WithTheGivenTriple()
    {
        _permissionChecker.GrantAll = true;
        var sut = CreateSut();

        await sut.AssignAsync(_tenantId, _targetUserId, _personaRoleId);

        var assigned = Assert.Single(_assignmentStore.Assigned);
        Assert.Equal((_tenantId, _targetUserId, _personaRoleId), assigned);

        var check = Assert.Single(_permissionChecker.Checks);
        Assert.Equal(_tenantId, check.TenantId);
        Assert.Equal(_callerId, check.UserId);
        Assert.Equal("personas.manage", check.PermissionCode);
    }

    [Fact]
    public async Task RevokeAsync_UnauthorizedCaller_ThrowsPersonaAuthorizationException_AndNeverCallsTheStore()
    {
        _permissionChecker.GrantAll = false;
        var sut = CreateSut();

        await Assert.ThrowsAsync<PersonaAuthorizationException>(
            () => sut.RevokeAsync(_tenantId, _targetUserId, _personaRoleId));

        Assert.Empty(_assignmentStore.RevokeAttempts);
    }

    [Fact]
    public async Task RevokeAsync_AuthorizedCaller_StoreReportsRevoked_DoesNotThrow()
    {
        _permissionChecker.GrantAll = true;
        _assignmentStore.RevokeResultToReturn = PersonaRevokeOutcome.Revoked;
        var sut = CreateSut();

        await sut.RevokeAsync(_tenantId, _targetUserId, _personaRoleId);

        var attempt = Assert.Single(_assignmentStore.RevokeAttempts);
        Assert.Equal((_tenantId, _targetUserId, _personaRoleId), attempt);
    }

    [Fact]
    public async Task RevokeAsync_AuthorizedCaller_StoreReportsNotAssigned_IsIdempotent_DoesNotThrow()
    {
        _permissionChecker.GrantAll = true;
        _assignmentStore.RevokeResultToReturn = PersonaRevokeOutcome.NotAssigned;
        var sut = CreateSut();

        await sut.RevokeAsync(_tenantId, _targetUserId, _personaRoleId);

        // No exception thrown - revoking a non-assigned persona is a benign no-op.
    }

    [Fact]
    public async Task RevokeAsync_AuthorizedCaller_StoreRejectsLastAdminGuard_ThrowsLastAdminAssignmentException()
    {
        _permissionChecker.GrantAll = true;
        _assignmentStore.RevokeResultToReturn = PersonaRevokeOutcome.RejectedLastAdminGuard;
        var sut = CreateSut();

        var ex = await Assert.ThrowsAsync<LastAdminAssignmentException>(
            () => sut.RevokeAsync(_tenantId, _targetUserId, _personaRoleId));

        Assert.Equal(_tenantId, ex.TenantId);
        Assert.Equal(_targetUserId, ex.UserId);
    }

    [Fact]
    public async Task ListAssignedAsync_DoesNotRequirePermission()
    {
        _permissionChecker.GrantAll = false; // unauthorized for WRITES, but reads are ungated
        _definitionReader.AssignedPersonas = new() { new Persona(_personaRoleId, "Viewer", new[] { "runs.view" }) };
        var sut = CreateSut();

        var personas = await sut.ListAssignedAsync(_tenantId, _targetUserId);

        Assert.Single(personas);
        Assert.Empty(_permissionChecker.Checks);
    }
}
