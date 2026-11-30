// File: ServiceGatedWritePermissionTests.cs
// HTTP-level proof for the Gateway writes whose permission is checked INSIDE the Tier 4 services (and, since build-platform-api-consolidation, ALSO declared on the route)
// (Projects, Queues, Assets, Personas) rather than by a controller policy. Real host, real JWT, real
// services over the real tables: for each write, a Viewer and a member with no persona get 403 and
// nothing is persisted, while an allowed persona (Admin or Project Owner, whichever the code is seeded
// for) succeeds and the row changes. Reads on these controllers stay open to any tenant member, which
// is recorded in the route-enumeration guard's allow-list rather than here.
//
// Seeded grants this relies on: projects.manage -> Admin, Project Owner; queues.manage and
// assets.manage -> Admin, Project Owner, Author; personas.manage -> Admin only.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the tests count the tenant's projects, queues, assets and persona grants to prove a
// refused write changed nothing, and persona assignment changes the tenant's grants (the lock's reset restores them).

using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Persona matrix for the service-gated Gateway writes - see this file's own header.</summary>
public sealed class ServiceGatedWritePermissionTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] Refused = { "Viewer", PersonaTenant.None };

    /// <summary>
    /// The service-gated routes this class covers, as "METHOD route" with every parameter shown as {}.
    /// The route-enumeration guard requires its service-gated allow-list entries to equal this set exactly.
    /// </summary>
    public static readonly string[] CoveredRoutes =
    {
        "POST api/v1/projects",
        "PUT api/v1/projects/{}",
        "POST api/v1/projects/{}/archive",
        "POST api/v1/projects/{}/restore",
        "POST api/v1/projects/{}/members",
        "DELETE api/v1/projects/{}/members/{}",
        "POST api/v1/queues",
        "POST api/v1/queues/{}/items",
        "POST api/v1/queues/{}/items/{}/requeue",
        "PUT api/v1/assets",
        "DELETE api/v1/assets/{}",
        "POST api/v1/personas/assign",
        "POST api/v1/personas/revoke",
    };

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public ServiceGatedWritePermissionTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Holds the fixed Test Settings tenant with a user per persona (the tests count its projects, queues, assets and persona grants).</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _tenant = _held.Tenant;
    }

    /// <summary>Releases the held tenant (queues, assets and workflows are purged, projects, memberships and persona grants are reset).</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>The seeded role id of a persona.</summary>
    private static async Task<Guid> RoleIdAsync(string persona)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RoleId FROM tenancy.Roles WHERE Name = @N";
        command.Parameters.AddWithValue("@N", persona);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Projects: create, rename, archive, add member and remove member need projects.manage (Admin, Project Owner).</summary>
    [Fact]
    public async Task Projects_Writes_RefusedPersonasGet403AndNothingChanges_AllowedPersonasSucceed()
    {
        var viewerRole = await RoleIdAsync("Viewer");
        var projectCount = "SELECT COUNT(*) FROM projects.Projects WHERE TenantId = @T";
        var projectsBefore = await PersonaTenant.ScalarAsync(projectCount, ("@T", _tenant.TenantId)); // the held tenant keeps projects that published rows of other tests pin, so "nothing created" is a before and after pair
        var original = FixedTestData.UniqueName("original");
        var renamed = FixedTestData.UniqueName("renamed");
        var target = _tenant.Users["Author"];

        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/projects", new { name = $"p-{persona}", description = "d" })).StatusCode);
        }

        Assert.Equal(projectsBefore, await PersonaTenant.ScalarAsync(projectCount, ("@T", _tenant.TenantId)));

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var created = await admin.PostAsJsonAsync("/api/v1/projects", new { name = original, description = "d" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var projectId = (await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("projectId").GetGuid();
        Assert.Equal(projectsBefore + 1, await PersonaTenant.ScalarAsync(projectCount, ("@T", _tenant.TenantId)));
        var statusBefore = await PersonaTenant.ScalarAsync("SELECT StatusId FROM projects.Projects WHERE ProjectId = @P", ("@P", projectId));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = target, personaRoleId = viewerRole })).StatusCode);
        var members = "SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P";
        // The creating Admin is a member (Project Owner persona) of the new project, plus the member just added.
        Assert.Equal(2, await PersonaTenant.ScalarAsync(members, ("@P", projectId)));

        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}", new { name = renamed, description = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/projects/{projectId}/archive", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = _tenant.Users["Approver"], personaRoleId = viewerRole })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"/api/v1/projects/{projectId}/members/{target}")).StatusCode);
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P AND Name = @N", ("@P", projectId), ("@N", original)));
        Assert.Equal(statusBefore, await PersonaTenant.ScalarAsync("SELECT StatusId FROM projects.Projects WHERE ProjectId = @P", ("@P", projectId)));
        Assert.Equal(2, await PersonaTenant.ScalarAsync(members, ("@P", projectId)));

        // A Project Owner persona holds projects.manage tenant-wide, but is not a member of this project: the same 404 as a missing project
        // (build-admin-users). Once an Admin makes them a member with the Project Owner persona they can manage it.
        using var owner = await _tenant.ClientAsync(_factory, "Project Owner");
        var ownerRole = await RoleIdAsync("Project Owner");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}", new { name = renamed, description = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { userId = _tenant.Users["Project Owner"], personaRoleId = ownerRole })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}", new { name = renamed, description = "x" })).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P AND Name = @N", ("@P", projectId), ("@N", renamed)));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/members/{target}")).StatusCode);
        Assert.Equal(2, await PersonaTenant.ScalarAsync(members, ("@P", projectId)));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/projects/{projectId}/archive", null)).StatusCode);
        Assert.NotEqual(statusBefore, await PersonaTenant.ScalarAsync("SELECT StatusId FROM projects.Projects WHERE ProjectId = @P", ("@P", projectId)));

        // Restore (build-admin-users) needs projects.manage plus Admin or owner: refused personas get 403 and the project stays archived;
        // the owner member restores it.
        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/projects/{projectId}/restore", null)).StatusCode);
        }

        Assert.NotEqual(statusBefore, await PersonaTenant.ScalarAsync("SELECT StatusId FROM projects.Projects WHERE ProjectId = @P", ("@P", projectId)));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PostAsync($"/api/v1/projects/{projectId}/restore", null)).StatusCode);
        Assert.Equal(statusBefore, await PersonaTenant.ScalarAsync("SELECT StatusId FROM projects.Projects WHERE ProjectId = @P", ("@P", projectId)));
    }

    /// <summary>Queues: create and add-item need queues.manage; a Viewer and a persona-less member are refused and nothing is stored.</summary>
    [Fact]
    public async Task Queues_Writes_RefusedPersonasGet403AndNothingChanges_AllowedPersonasSucceed()
    {
        var queueCount = "SELECT COUNT(*) FROM queues.WorkQueues WHERE TenantId = @T";
        var queuesBefore = await PersonaTenant.ScalarAsync(queueCount, ("@T", _tenant.TenantId)); // before and after, not zero and one: the held tenant may keep queues that other tests' rows pin
        var queueName = FixedTestData.UniqueName("orders");

        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/queues", new { name = $"q-{persona}", maxRetries = 1, projectId = (Guid?)null })).StatusCode);
        }

        Assert.Equal(queuesBefore, await PersonaTenant.ScalarAsync(queueCount, ("@T", _tenant.TenantId)));

        using var owner = await _tenant.ClientAsync(_factory, "Project Owner");
        var created = await owner.PostAsJsonAsync("/api/v1/queues", new { name = queueName, maxRetries = 1, projectId = (Guid?)null });
        Assert.True(created.IsSuccessStatusCode, $"create queue returned {created.StatusCode}");
        Assert.Equal(queuesBefore + 1, await PersonaTenant.ScalarAsync(queueCount, ("@T", _tenant.TenantId)));
        var queueId = await PersonaTenant.ScalarGuidAsync("SELECT QueueId FROM queues.WorkQueues WHERE TenantId = @T AND Name = @N", ("@T", _tenant.TenantId), ("@N", queueName));

        var item = new { specificContentJson = "{\"a\":1}", reference = (string?)null, priority = 1, dueDate = (DateTime?)null };
        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/queues/{queueId}/items", item)).StatusCode);
        }

        var items = "SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q";
        Assert.Equal(0, await PersonaTenant.ScalarAsync(items, ("@Q", queueId)));

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var added = await admin.PostAsJsonAsync($"/api/v1/queues/{queueId}/items", item);
        Assert.True(added.IsSuccessStatusCode, $"add item returned {added.StatusCode}");
        Assert.Equal(1, await PersonaTenant.ScalarAsync(items, ("@Q", queueId)));

        // Re-queue: needs queues.manage, 403 before any lookup, 404 for unknown, 204 for Failed, 409 once New.
        var itemId = await PersonaTenant.ScalarGuidAsync("SELECT ItemId FROM queues.QueueItems WHERE QueueId = @Q", ("@Q", queueId));
        await PersonaTenant.ScalarAsync("UPDATE queues.QueueItems SET StatusId = 4, RetryCount = 3, EndedAt = SYSUTCDATETIME(), ExceptionMessage = 'boom' WHERE ItemId = @I; SELECT @@ROWCOUNT;", ("@I", itemId));
        var requeueRoute = $"/api/v1/queues/{queueId}/items/{itemId}/requeue";
        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(requeueRoute, null)).StatusCode);
        }

        Assert.Equal(4, await PersonaTenant.ScalarAsync("SELECT StatusId FROM queues.QueueItems WHERE ItemId = @I", ("@I", itemId)));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/queues/{queueId}/items/{Guid.NewGuid()}/requeue", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync(requeueRoute, null)).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT StatusId FROM queues.QueueItems WHERE ItemId = @I", ("@I", itemId)));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync(requeueRoute, null)).StatusCode);

        var page = await admin.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/v1/queues/{queueId}/items?status=New");
        Assert.Equal(1, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/v1/queues/{queueId}/items?status=Bogus")).StatusCode);
    }

    /// <summary>Assets: upsert and delete need assets.manage; a Viewer and a persona-less member are refused and the asset is untouched.</summary>
    [Fact]
    public async Task Assets_Writes_RefusedPersonasGet403AndNothingChanges_AllowedPersonasSucceed()
    {
        var assetCount = "SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T AND Name = 'greeting'";
        var upsert = new { name = "greeting", projectId = (Guid?)null, assetTypeName = "Text", textValue = "hello" };

        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/v1/assets", upsert)).StatusCode);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync(assetCount, ("@T", _tenant.TenantId)));

        using var owner = await _tenant.ClientAsync(_factory, "Project Owner");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync("/api/v1/assets", upsert)).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync(assetCount, ("@T", _tenant.TenantId)));

        foreach (var persona in Refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync("/api/v1/assets/greeting")).StatusCode);
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync(assetCount, ("@T", _tenant.TenantId)));

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/assets/greeting")).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync(assetCount, ("@T", _tenant.TenantId)));
    }

    /// <summary>Personas: assign and revoke need personas.manage, which only Admin holds (a Project Owner is refused too).</summary>
    [Fact]
    public async Task Personas_Writes_RefusedPersonasGet403AndNothingChanges_OnlyAdminSucceeds()
    {
        var approverRole = await RoleIdAsync("Approver");
        var member = _tenant.Users["Author"];
        var grants = $"SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE TenantId = @T AND UserId = @U AND RoleId = '{approverRole}'";
        var body = new { userId = member, personaRoleId = approverRole };

        foreach (var persona in new[] { "Viewer", PersonaTenant.None, "Project Owner" })
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/personas/assign", body)).StatusCode);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync(grants, ("@T", _tenant.TenantId), ("@U", member)));

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/v1/personas/assign", body)).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync(grants, ("@T", _tenant.TenantId), ("@U", member)));

        foreach (var persona in new[] { "Viewer", PersonaTenant.None, "Project Owner" })
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/personas/revoke", body)).StatusCode);
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync(grants, ("@T", _tenant.TenantId), ("@U", member)));

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync("/api/v1/personas/revoke", body)).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync(grants, ("@T", _tenant.TenantId), ("@U", member)));
    }
}
