// File: ProjectMemberDisplayNameHttpTests.cs
// build-membership-hardening, member list: GET /api/v1/projects/{id}/members returns each member's display name, resolved
// server-side through the tenant's own user directory, so the Console never has to show "Unknown user" for a real member.
// Proven through the real Gateway host and the real database. Email is deliberately not returned (the directory is
// name-only and every project member may read this list). The database itself (FK_ProjectMembers_TenantUser) refuses a
// member row for a user outside the tenant, and the name join is also constrained to the tenant's own user rows.

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Member display names over HTTP; see this file's header.</summary>
public sealed class ProjectMemberDisplayNameHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private const string AuthorName = "Test Main Maker";
    private const string OwnerName = "Test Main Project Owner";
    private readonly FixedTestData.Scope _scope = FixedTestData.CreateScope();
    private PersonaTenant _t = null!;
    private Guid _project, _author, _owner;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ProjectMemberDisplayNameHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a project in the fixed Test Main tenant with two members, the fixed Maker and the fixed Project Owner, whose fixed display names are the ones read back.</summary>
    /// <remarks>Steps: 1. Use the fixed Test Main users (no display name is changed). 2. Create a uniquely named project with the two members through the scope.</remarks>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _author = _t.Users["Author"];
        _owner = _t.Users["Project Owner"];
        _project = await _scope.CreateProjectAsync(
            _t.TenantId, _t.Users["Admin"], "names",
            (_author, FixedTestData.Personas.Author), (_owner, FixedTestData.Personas.ProjectOwner));
    }

    /// <summary>Removes the project and its members by id.</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync() => await _scope.DisposeAsync();

    /// <summary>Every member carries its display name and no email address is returned.</summary>
    [Fact]
    public async Task ListMembers_ReturnsDisplayNames_AndNoEmail()
    {
        using var client = await _t.ClientAsync(_factory, "Admin");
        using var response = await client.GetAsync($"/api/v1/projects/{_project}/members");
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = JsonDocument.Parse(text).RootElement.GetProperty("items").EnumerateArray().ToDictionary(r => r.GetProperty("userId").GetGuid());
        Assert.Equal(AuthorName, rows[_author].GetProperty("displayName").GetString());
        Assert.Equal(OwnerName, rows[_owner].GetProperty("displayName").GetString());
        Assert.DoesNotContain("@test.agentplatform.local", text);
    }

    /// <summary>A member of the project (not an Admin) reads the same names; a non-member gets the usual 404.</summary>
    [Fact]
    public async Task ListMembers_AsMember_ReturnsNames_AsNonMember_Is404()
    {
        using var member = await _t.ClientAsync(_factory, "Author");
        using var ok = await member.GetAsync($"/api/v1/projects/{_project}/members");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains(OwnerName, await ok.Content.ReadAsStringAsync());

        using var outsider = await _t.ClientAsync(_factory, "Viewer");
        using var hidden = await outsider.GetAsync($"/api/v1/projects/{_project}/members");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }
}
