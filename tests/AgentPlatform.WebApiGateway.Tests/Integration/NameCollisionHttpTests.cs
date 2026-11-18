// File: NameCollisionHttpTests.cs
// build-membership-hardening, name collisions: project names are unique per tenant, so a precise "already exists" answer could
// reveal that a project the caller cannot reach uses a name. Through the real host and database this proves that creating or
// renaming a project onto a taken name answers 409 with the SAME generic message and the code "name_not_available" whether the
// clash is with a project the caller can see or with a hidden one, and that the body never carries the colliding name, a project
// id, or the tenant id. Project names stay unique per tenant.
// build-workflow-names-per-project: WORKFLOW names are unique only inside a project (or among workflows with no project), so a
// workflow in a hidden project no longer collides with anything the caller does: the former "hidden workflow" collisions now
// succeed (that is the existence oracle being removed), while a collision inside the caller's own project is still the generic 409.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Generic name-collision answers over HTTP; see this file's header.</summary>
public sealed class NameCollisionHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string GenericMessage = "That name is not available. Choose a different name.";

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private string _hiddenProjectName = null!, _hiddenWorkflowName = null!, _ownProjectName = null!;
    private Guid _hiddenProject, _ownProject;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public NameCollisionHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a hidden project (no members) with a workflow, and a project the Project Owner is a member of.</summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        var tag = Guid.NewGuid().ToString("N")[..10];
        _hiddenProjectName = "Secret-Reorg-" + tag;
        _hiddenWorkflowName = "Secret-Workflow-" + tag;
        _ownProjectName = "Mine-" + tag;
        _hiddenProject = Guid.NewGuid();
        _ownProject = Guid.NewGuid();
        await InsertProjectAsync(_hiddenProject, _hiddenProjectName);
        await InsertProjectAsync(_ownProject, _ownProjectName);
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Project Owner';",
            ("@P", _ownProject), ("@U", _t.Users["Project Owner"]), ("@T", _t.TenantId));
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", Guid.NewGuid()), ("@T", _t.TenantId), ("@N", _hiddenWorkflowName), ("@U", _t.Users["Admin"]), ("@P", _hiddenProject));
    }

    /// <summary>Nothing to clean up (throwaway tenant).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Creating a project with a hidden project's name gives the generic answer, identical to a clash with a visible project's name.</summary>
    [Fact]
    public async Task ProjectCreate_CollisionWithHiddenOrVisible_SameGenericAnswer()
    {
        var hidden = await SendAsync("Project Owner", HttpMethod.Post, "/api/v1/projects", new { name = _hiddenProjectName, description = (string?)null });
        var visible = await SendAsync("Project Owner", HttpMethod.Post, "/api/v1/projects", new { name = _ownProjectName, description = (string?)null });

        AssertGeneric(hidden, _hiddenProjectName);
        AssertGeneric(visible, _ownProjectName);
        Assert.Equal(hidden.Normalised, visible.Normalised);
    }

    /// <summary>Renaming a project onto a hidden project's name gives the generic answer.</summary>
    [Fact]
    public async Task ProjectRename_CollisionWithHiddenProject_GenericAnswer()
    {
        var reply = await SendAsync("Project Owner", HttpMethod.Put, $"/api/v1/projects/{_ownProject}", new { name = _hiddenProjectName, description = (string?)null });

        AssertGeneric(reply, _hiddenProjectName);
    }

    /// <summary>
    /// Creating a workflow (with no project, or in the caller's own project) with the name a workflow in a HIDDEN project holds now succeeds: names
    /// are per project, so nothing about the hidden project can be learned. A repeat inside the same scope is the generic 409 (message and
    /// code unchanged), with no name, ids or tenant in the body.
    /// </summary>
    [Fact]
    public async Task WorkflowCreate_SameNameAsHiddenProjectsWorkflow_Succeeds_RepeatInSameScopeIsGeneric409()
    {
        await AddAuthorMemberAsync();
        var noProject = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = _hiddenWorkflowName, description = (string?)null, projectId = (Guid?)null });
        var ownProject = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = _hiddenWorkflowName, description = (string?)null, projectId = (Guid?)_ownProject });
        var repeat = await SendAsync("Author", HttpMethod.Post, "/api/v1/workflows", new { name = _hiddenWorkflowName, description = (string?)null, projectId = (Guid?)_ownProject });

        Assert.Equal(HttpStatusCode.Created, noProject.Status);
        Assert.Equal(HttpStatusCode.Created, ownProject.Status);
        Assert.Equal(HttpStatusCode.Conflict, repeat.Status);
        Assert.Equal(GenericMessage, repeat.Json.GetProperty("error").GetString());
        Assert.Equal("name_not_available", repeat.Json.GetProperty("code").GetString());
        Assert.DoesNotContain(_hiddenWorkflowName, repeat.Body);
        Assert.DoesNotContain(_t.TenantId.ToString(), repeat.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Renaming a workflow onto the name a workflow in a hidden project holds now succeeds (204); onto a name taken in its own project it is the generic 409.</summary>
    [Fact]
    public async Task WorkflowRename_OntoHiddenProjectsName_Succeeds_OntoOwnProjectsName_IsGeneric409()
    {
        var mine = Guid.NewGuid();
        var peer = "peer-" + Guid.NewGuid().ToString("N");
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", mine), ("@T", _t.TenantId), ("@N", "mine-" + mine.ToString("N")), ("@U", _t.Users["Admin"]), ("@P", _ownProject));
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", Guid.NewGuid()), ("@T", _t.TenantId), ("@N", peer), ("@U", _t.Users["Admin"]), ("@P", _ownProject));
        await AddAuthorMemberAsync();

        var toHidden = await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{mine}", new { name = _hiddenWorkflowName, description = (string?)null });
        var toPeer = await SendAsync("Author", HttpMethod.Put, $"/api/v1/workflows/{mine}", new { name = peer, description = (string?)null });

        Assert.Equal(HttpStatusCode.NoContent, toHidden.Status);
        Assert.Equal(HttpStatusCode.Conflict, toPeer.Status);
        Assert.Equal(GenericMessage, toPeer.Json.GetProperty("error").GetString());
        Assert.Equal("name_not_available", toPeer.Json.GetProperty("code").GetString());
        Assert.DoesNotContain(peer, toPeer.Body);
    }

    /// <summary>Makes the Author persona a member of the caller's own project (idempotent).</summary>
    private Task AddAuthorMemberAsync() =>
        ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author' AND NOT EXISTS (SELECT 1 FROM projects.ProjectMembers WHERE ProjectId = @P AND UserId = @U);",
            ("@P", _ownProject), ("@U", _t.Users["Author"]), ("@T", _t.TenantId));

    /// <summary>One response.</summary>
    private sealed record Reply(HttpStatusCode Status, string Body, JsonElement Json, string Normalised);

    /// <summary>Asserts the generic project-collision problem: 409, fixed title, code, and no name, project id or tenant id.</summary>
    /// <param name="reply">The response.</param>
    /// <param name="collidingName">The name that clashed.</param>
    private void AssertGeneric(Reply reply, string collidingName)
    {
        Assert.Equal(HttpStatusCode.Conflict, reply.Status);
        Assert.Equal(GenericMessage, reply.Json.GetProperty("title").GetString());
        Assert.Equal("name_not_available", reply.Json.GetProperty("code").GetString());
        Assert.DoesNotContain(collidingName, reply.Body);
        Assert.DoesNotContain(_hiddenProject.ToString(), reply.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_t.TenantId.ToString(), reply.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Sends one request as a persona of the throwaway tenant.</summary>
    /// <param name="persona">The persona.</param>
    /// <param name="method">The method.</param>
    /// <param name="path">The path.</param>
    /// <param name="body">The JSON body.</param>
    private async Task<Reply> SendAsync(string persona, HttpMethod method, string path, object body)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.TrimStart().StartsWith('{') ? JsonDocument.Parse(text).RootElement.Clone() : default;
        var title = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("title", out var t) ? t.GetString() : text;
        return new Reply(response.StatusCode, text, json, $"{(int)response.StatusCode}|{title}");
    }

    /// <summary>Inserts a project of the throwaway tenant.</summary>
    /// <param name="id">The project id.</param>
    /// <param name="name">The project name.</param>
    private Task InsertProjectAsync(Guid id, string name) =>
        ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _t.TenantId), ("@N", name), ("@U", _t.Users["Admin"]));

    /// <summary>Executes one parameterized statement.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
