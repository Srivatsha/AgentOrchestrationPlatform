// File: ChatSessionProjectFromWorkflowHttpTests.cs
// build-membership-hardening, chat sessions: a session created for a workflow takes its project from the WORKFLOW (looked up
// server-side), never from the request body. Proven end to end through the real Gateway host, the real database and the
// real project access policy:
//   - a forged or conflicting ProjectId in the body is ignored (the stored project is the workflow's own);
//   - a workflow with no project makes a project-less session even when the body names a project;
//   - a hidden workflow is the same 404 as a missing one, and nothing is stored;
//   - a workflow-less (project-scoped) session still requires access to the named project (hidden = missing = 404).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Chat-session project derivation over HTTP; see this file's header.</summary>
public sealed class ChatSessionProjectFromWorkflowHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private Guid _projectA, _projectB, _hiddenProject, _workflowA, _workflowNoProject, _workflowHidden;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public ChatSessionProjectFromWorkflowHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>
    /// Seeds projects in the fixed Test Main tenant: the Author is a member of projects A and B but not of a third, hidden project. The "Author" here is the fixed
    /// Maker+Checker user, whom no other test creates chat sessions for, so the session count of that one user is this class's own.
    /// </summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _t.Users["Author"] = FixedTestData.Users.MainMakerChecker;
        _projectA = await NewProjectAsync("csA");
        _projectB = await NewProjectAsync("csB");
        _hiddenProject = await NewProjectAsync("csH");
        await AddMemberAsync(_projectA, _t.Users["Author"]);
        await AddMemberAsync(_projectB, _t.Users["Author"]);
        _workflowA = await NewWorkflowAsync(_projectA);
        _workflowNoProject = await NewWorkflowAsync(null);
        _workflowHidden = await NewWorkflowAsync(_hiddenProject);
    }

    /// <summary>Nothing to clean up here: the projects and workflows are uniquely named in the fixed tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>A workflow of project A with a body naming member project B: the session is stored in A.</summary>
    [Fact]
    public async Task Create_WithWorkflow_ConflictingMemberProjectInBody_IsIgnored()
    {
        var sessionId = await CreateOkAsync(_projectB, _workflowA);

        Assert.Equal(_projectA, await StoredProjectAsync(sessionId));
    }

    /// <summary>A workflow of project A with a body naming a project the caller cannot reach: still 201, stored in A, and nothing about the hidden project leaks.</summary>
    [Fact]
    public async Task Create_WithWorkflow_ForgedHiddenProjectInBody_IsIgnored()
    {
        var sessionId = await CreateOkAsync(_hiddenProject, _workflowA);

        Assert.Equal(_projectA, await StoredProjectAsync(sessionId));
    }

    /// <summary>A project-less workflow makes a project-less session even when the body names a project.</summary>
    [Fact]
    public async Task Create_WithProjectlessWorkflow_BodyProjectIsIgnored_SessionHasNoProject()
    {
        var sessionId = await CreateOkAsync(_projectA, _workflowNoProject);

        Assert.Null(await StoredProjectAsync(sessionId));
    }

    /// <summary>A hidden workflow is the same 404 as a missing workflow and no session row is written.</summary>
    [Fact]
    public async Task Create_HiddenWorkflow_SameAs404ForMissing_NothingStored()
    {
        var before = await SessionCountAsync();
        var hidden = await PostAsync(null, _workflowHidden);
        var missing = await PostAsync(null, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        Assert.Equal(HttpStatusCode.NotFound, missing.Status);
        Assert.Equal(missing.Normalised, hidden.Normalised);
        Assert.Equal(before, await SessionCountAsync());
    }

    /// <summary>A workflow-less session is scoped by the body project, which must be reachable: a member project is stored, a hidden one is 404.</summary>
    [Fact]
    public async Task Create_WithoutWorkflow_BodyProjectMustBeReachable()
    {
        var sessionId = await CreateOkAsync(_projectB, null);
        Assert.Equal(_projectB, await StoredProjectAsync(sessionId));

        var hidden = await PostAsync(_hiddenProject, null);
        var missing = await PostAsync(Guid.NewGuid(), null);
        Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
        Assert.Equal(missing.Normalised, hidden.Normalised);
    }

    /// <summary>One create response.</summary>
    private sealed record Reply(HttpStatusCode Status, JsonElement Json, string Normalised);

    /// <summary>POSTs a create-session request as the Author.</summary>
    /// <param name="projectId">Body project.</param>
    /// <param name="workflowId">Body workflow.</param>
    private async Task<Reply> PostAsync(Guid? projectId, Guid? workflowId)
    {
        using var client = await _t.ClientAsync(_factory, "Author");
        using var response = await client.PostAsJsonAsync("/api/v1/workflow-studio/sessions", new { projectId, workflowId, title = "t" });
        var text = await response.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(text).RootElement.Clone();
        var title = json.TryGetProperty("title", out var t) ? System.Text.RegularExpressions.Regex.Replace(t.GetString() ?? "", "[0-9a-fA-F-]{36}", "{id}") : "";
        return new Reply(response.StatusCode, json, $"{(int)response.StatusCode}|{title}");
    }

    /// <summary>Creates a session expecting 201 and returns its id.</summary>
    /// <param name="projectId">Body project.</param>
    /// <param name="workflowId">Body workflow.</param>
    private async Task<Guid> CreateOkAsync(Guid? projectId, Guid? workflowId)
    {
        var reply = await PostAsync(projectId, workflowId);
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        return reply.Json.GetProperty("sessionId").GetGuid();
    }

    /// <summary>Reads the project stored on a session row.</summary>
    /// <param name="sessionId">The session.</param>
    private static async Task<Guid?> StoredProjectAsync(Guid sessionId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ProjectId FROM studio.ChatSessions WHERE SessionId = @S;";
        command.Parameters.AddWithValue("@S", sessionId);
        var value = await command.ExecuteScalarAsync();
        return value is Guid g ? g : null;
    }

    /// <summary>Counts the sessions of the Author user (nobody else creates sessions for that user, so the count is stable while other tests run in the same tenant).</summary>
    private async Task<long> SessionCountAsync() =>
        await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM studio.ChatSessions WHERE TenantId = @T AND OwnerUserId = @U", ("@T", _t.TenantId), ("@U", _t.Users["Author"]));

    /// <summary>Executes one parameterized statement.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts a project of the throwaway tenant.</summary>
    /// <param name="label">A name prefix.</param>
    private async Task<Guid> NewProjectAsync(string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _t.TenantId), ("@N", $"{label}-{id:N}"), ("@U", _t.Users["Admin"]));
        return id;
    }

    /// <summary>Adds a member carrying the Author persona.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The user.</param>
    private async Task AddMemberAsync(Guid projectId, Guid userId) =>
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = 'Author';",
            ("@P", projectId), ("@U", userId), ("@T", _t.TenantId));

    /// <summary>Inserts a workflow, optionally in a project.</summary>
    /// <param name="projectId">The project, or null.</param>
    private async Task<Guid> NewWorkflowAsync(Guid? projectId)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, @U, SYSUTCDATETIME(), @P);",
            ("@W", id), ("@T", _t.TenantId), ("@N", $"cswf-{id:N}"), ("@U", _t.Users["Admin"]), ("@P", projectId));
        return id;
    }
}
