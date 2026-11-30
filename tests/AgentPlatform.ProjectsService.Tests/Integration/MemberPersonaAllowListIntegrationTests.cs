// File: MemberPersonaAllowListIntegrationTests.cs
// Real-database proof of the project-member persona allow-list (owner decision 2026-11-29): Project Owner, Author,
// Approver, Viewer and Operator are assignable member personas; Admin and an unknown id are not. The REAL
// EfProjectMemberStore reads tenancy.Roles, so the check is made against the seeded persona rows by name. No
// tenant, user or role is created: tenancy.Roles is not tenant-scoped, so any ambient tenant id serves the context.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Xunit;

/// <summary>Real-database tests of <c>EfProjectMemberStore.IsAssignableMemberPersonaAsync</c>; see this file's header.</summary>
public sealed class MemberPersonaAllowListIntegrationTests
{
    /// <summary>Resolves a seeded persona id by name, read straight from the table.</summary>
    /// <param name="name">The persona name.</param>
    private static async Task<Guid> RoleIdAsync(string name)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RoleId FROM tenancy.Roles WHERE Name = @N;";
        command.Parameters.AddWithValue("@N", name);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Every allow-list persona, Operator included, is assignable.</summary>
    /// <param name="name">The persona name.</param>
    [Theory]
    [InlineData("Project Owner")]
    [InlineData("Author")]
    [InlineData("Approver")]
    [InlineData("Viewer")]
    [InlineData("Operator")]
    public async Task IsAssignableMemberPersonaAsync_AllowListedPersona_IsAssignable(string name)
    {
        await using var db = TestSupport.BuildTenantScopedContext(Guid.NewGuid());
        var store = new EfProjectMemberStore(db);

        Assert.True(await store.IsAssignableMemberPersonaAsync(await RoleIdAsync(name)));
    }

    /// <summary>Admin and an unknown id stay refused.</summary>
    [Fact]
    public async Task IsAssignableMemberPersonaAsync_AdminAndUnknownId_AreNotAssignable()
    {
        await using var db = TestSupport.BuildTenantScopedContext(Guid.NewGuid());
        var store = new EfProjectMemberStore(db);

        Assert.False(await store.IsAssignableMemberPersonaAsync(await RoleIdAsync("Admin")));
        Assert.False(await store.IsAssignableMemberPersonaAsync(Guid.NewGuid()));
    }

    /// <summary>The allow-list holds exactly the five names, Admin not among them.</summary>
    [Fact]
    public void AllowedPersonaNames_AreTheFiveMemberPersonas()
    {
        Assert.Equal(
            new[] { "Approver", "Author", "Operator", "Project Owner", "Viewer" },
            ProjectMemberPersonaNotAllowedException.AllowedPersonaNames.OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }
}
