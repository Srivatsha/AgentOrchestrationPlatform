// File: RunOriginHttpTests.cs
// build-run-origin read model over the real Platform API host and the real SQL database (no doubles): the "startedBy" label of a run
// (person, re-run, Queue, Email, Schedule, Webhook), the server-side "startedByKind" filter, project scoping through the existing
// membership rules (a project the caller cannot reach and another tenant's runs never appear, in the list or the filter), and the detail
// "ranOn" / "resumedOn" host data (older runs with no host row show none; a resume on the same Runner shows no Resumed line).
// Queue step 16: the test holds the fixed Test Isolation tenant (the tenant under test) and Test Settings (the other tenant) through HeldTenants;
// no tenant or user is created. Projects, workflows, runs, triggers, queues and the intake are this test's own rows, removed when it ends.

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Run origin on the run list and run detail; see this file's header.</summary>
public sealed class RunOriginHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private const string Dot = " · ";

    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _t = null!;
    private PersonaTenant _other = null!;
    private Guid _projectA, _projectB, _projectO;
    private Guid _connection, _definition, _intake;
    private string _workflowAName = string.Empty, _queueName = string.Empty, _intakeName = string.Empty, _authorName = string.Empty;
    private Guid _person, _rerun, _queue, _schedule, _webhook, _email, _hidden, _foreign, _moved, _sameRunner, _noHost;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public RunOriginHttpTests(PrincipalKindHttpTests.PlatformFactory factory) => _factory = factory;

    /// <summary>Seeds two tenants' projects, workflows, triggers, queue, intake and one run per origin.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync(withOther: true);
        _t = _held.Tenant;
        _other = _held.Other!;
        _projectA = await NewProjectAsync(_t, "A");
        _projectB = await NewProjectAsync(_t, "B");
        _projectO = await NewProjectAsync(_other, "O");
        await AddMemberAsync(_t, _projectA, _t.Users["Author"], "Author");
        _authorName = (string)(await ScalarAsync("SELECT DisplayName FROM tenancy.Users WHERE UserId = @U", ("@U", _t.Users["Author"])))!;

        var wfA = await NewWorkflowAsync(_t, _projectA, "Monday report");
        _workflowAName = (string)(await ScalarAsync("SELECT Name FROM registry.WorkflowDefinitions WHERE WorkflowId = @W", ("@W", wfA.WorkflowId)))!;
        var wfB = await NewWorkflowAsync(_t, _projectB, "Hidden flow");
        var wfO = await NewWorkflowAsync(_other, _projectO, "Foreign flow");

        var queueId = Guid.NewGuid();
        _queueName = "origin-q-" + queueId.ToString("N")[..8];
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @N);", ("@Q", queueId), ("@T", _t.TenantId), ("@P", _projectA), ("@N", _queueName));
        var queueTrigger = await NewTriggerAsync(wfA.WorkflowId, "Queue", $"{{\"queueId\":\"{queueId}\",\"maxConcurrency\":1}}");
        var cronTrigger = await NewTriggerAsync(wfA.WorkflowId, "Cron", "{\"cron\":\"0 6 * * 1\"}");
        var webhookTrigger = await NewTriggerAsync(wfA.WorkflowId, "Webhook", "{}");
        var hiddenQueueTrigger = await NewTriggerAsync(wfB.WorkflowId, "Queue", $"{{\"queueId\":\"{queueId}\",\"maxConcurrency\":1}}");
        var messageId = await NewIntakeMessageAsync(queueId);

        var author = _t.Users["Author"];
        _person = await NewRunAsync(_t, wfA, startedBy: author, minutesAgo: 10);
        _rerun = await NewRunAsync(_t, wfA, startedBy: author, rerunOf: _person, minutesAgo: 9);
        _queue = await NewRunAsync(_t, wfA, trigger: queueTrigger, minutesAgo: 8);
        _schedule = await NewRunAsync(_t, wfA, trigger: cronTrigger, minutesAgo: 7);
        _webhook = await NewRunAsync(_t, wfA, trigger: webhookTrigger, minutesAgo: 6);
        _email = await NewRunAsync(_t, wfA, intakeMessage: messageId, minutesAgo: 5);
        _moved = await NewRunAsync(_t, wfA, startedBy: author, minutesAgo: 4);
        _sameRunner = await NewRunAsync(_t, wfA, startedBy: author, minutesAgo: 3);
        _noHost = await NewRunAsync(_t, wfA, startedBy: author, minutesAgo: 2);
        _hidden = await NewRunAsync(_t, wfB, trigger: hiddenQueueTrigger, minutesAgo: 1);
        _foreign = await NewRunAsync(_other, wfO, startedBy: _other.Users["Author"], minutesAgo: 1);

        await AddHostAsync(_moved, 1, "Start", null, "runner-a", "BOX-A", "CORP\\svc-a");
        await AddHostAsync(_moved, 2, "Resume", "Approval", "runner-b", "BOX-B", "CORP\\svc-b");
        await AddHostAsync(_sameRunner, 1, "Start", null, "runner-a", "BOX-A", "CORP\\svc-a");
        await AddHostAsync(_sameRunner, 2, "Resume", "Timer", "runner-a", "BOX-A", "CORP\\svc-a");
    }

    /// <summary>Releases the held tenants (purging workflow, run, trigger, queue and intake rows), then removes this test's projects and mailbox connection.</summary>
    public async Task DisposeAsync()
    {
        await _held.DisposeAsync();
        foreach (var project in new[] { _projectA, _projectB, _projectO })
        {
            await ExecAsync("DELETE FROM projects.ProjectMembers WHERE ProjectId = @P; DELETE FROM projects.Projects WHERE ProjectId = @P;", ("@P", project));
        }

        await ExecAsync(
            "DELETE FROM connectors.ConnectionRevisions WHERE ConnectionId = @C; DELETE FROM connectors.Connections WHERE ConnectionId = @C; DELETE FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;",
            ("@C", _connection), ("@D", _definition));
    }

    /// <summary>A person shows their display name; a re-run adds " · Run again"; each trigger type shows its type and name; an email-born run shows the intake name.</summary>
    [Fact]
    public async Task List_ShowsTheLabelOfEveryOrigin()
    {
        var items = await ListAsync("Author", $"projectId={_projectA}");

        Assert.Equal(("Person", _authorName, false), Origin(items, _person));
        Assert.Equal(("Person", _authorName + Dot + "Run again", true), Origin(items, _rerun));
        Assert.Equal(("Queue", "Queue" + Dot + _queueName, false), Origin(items, _queue));
        Assert.Equal(("Schedule", "Schedule" + Dot + _workflowAName, false), Origin(items, _schedule));
        Assert.Equal(("Webhook", "Webhook" + Dot + _workflowAName, false), Origin(items, _webhook));
        Assert.Equal(("Email", "Email" + Dot + _intakeName, false), Origin(items, _email));
    }

    /// <summary>The kind filter returns only that kind, and "Person" includes re-runs.</summary>
    [Theory]
    [InlineData("Person", 5)]
    [InlineData("Queue", 1)]
    [InlineData("Email", 1)]
    [InlineData("Schedule", 1)]
    [InlineData("Webhook", 1)]
    public async Task Filter_ReturnsOnlyTheKind(string kind, int expected)
    {
        var items = await ListAsync("Author", $"projectId={_projectA}&startedByKind={kind}");

        Assert.Equal(expected, items.Count);
        Assert.All(items, item => Assert.Equal(kind, item.GetProperty("startedBy").GetProperty("kind").GetString()));
    }

    /// <summary>The kind filter is case-insensitive; an unknown kind is a 400 and no kind means everyone.</summary>
    [Fact]
    public async Task Filter_ValueRules()
    {
        Assert.Single(await ListAsync("Author", $"projectId={_projectA}&startedByKind=queue"));
        using var client = await _t.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/runs?startedByKind=Robot")).StatusCode);
        Assert.Equal(9, (await ListAsync("Author", $"projectId={_projectA}")).Count);
    }

    /// <summary>A member never sees the run of a project she is not in, even through the filter; an Admin does; another tenant's run never appears for either.</summary>
    [Fact]
    public async Task ProjectScoping_AppliesToTheFilterToo()
    {
        var authorQueue = await ListAsync("Author", "startedByKind=Queue");
        Assert.DoesNotContain(authorQueue, i => i.GetProperty("runId").GetString() == _hidden.ToString());
        Assert.Contains(authorQueue, i => i.GetProperty("runId").GetString() == _queue.ToString());

        var adminQueue = await ListAsync("Admin", "startedByKind=Queue");
        Assert.Contains(adminQueue, i => i.GetProperty("runId").GetString() == _hidden.ToString());

        var adminPeople = await ListAsync("Admin", "startedByKind=Person");
        Assert.DoesNotContain(adminPeople, i => i.GetProperty("runId").GetString() == _foreign.ToString());
        var otherAdmin = await ListAsync("Admin", "startedByKind=Person", _other);
        Assert.Contains(otherAdmin, i => i.GetProperty("runId").GetString() == _foreign.ToString());
        Assert.DoesNotContain(otherAdmin, i => i.GetProperty("runId").GetString() == _person.ToString());
    }

    /// <summary>A run that continued on another Runner after a wait shows ranOn (the start) and resumedOn (the other Runner, after approval).</summary>
    [Fact]
    public async Task Detail_ShowsRanOnAndResumedOn_WhenTheRunnerDiffers()
    {
        var run = await GetAsync("Author", _moved);

        var ranOn = run.GetProperty("ranOn");
        Assert.Equal(("BOX-A", "runner-a", "CORP\\svc-a"), (ranOn.GetProperty("machineName").GetString(), ranOn.GetProperty("runnerId").GetString(), ranOn.GetProperty("runAs").GetString()));
        var resumedOn = run.GetProperty("resumedOn");
        Assert.Equal(("BOX-B", "runner-b", "CORP\\svc-b", "approval"),
            (resumedOn.GetProperty("machineName").GetString(), resumedOn.GetProperty("runnerId").GetString(), resumedOn.GetProperty("runAs").GetString(), resumedOn.GetProperty("after").GetString()));
        Assert.Equal("Person", run.GetProperty("startedBy").GetProperty("kind").GetString());
    }

    /// <summary>A resume on the same Runner shows ranOn and no resumedOn.</summary>
    [Fact]
    public async Task Detail_HasNoResumedOn_WhenTheRunnerIsTheSame()
    {
        var run = await GetAsync("Author", _sameRunner);

        Assert.Equal("runner-a", run.GetProperty("ranOn").GetProperty("runnerId").GetString());
        Assert.True(!run.TryGetProperty("resumedOn", out var resumed) || resumed.ValueKind == JsonValueKind.Null);
    }

    /// <summary>An older run with no host row shows no ranOn and no resumedOn (but still shows startedBy).</summary>
    [Fact]
    public async Task Detail_ForARunWithNoHostRow_ShowsNoHostData()
    {
        var run = await GetAsync("Author", _noHost);

        Assert.True(!run.TryGetProperty("ranOn", out var ran) || ran.ValueKind == JsonValueKind.Null);
        Assert.True(!run.TryGetProperty("resumedOn", out var resumed) || resumed.ValueKind == JsonValueKind.Null);
        Assert.Equal(_authorName, run.GetProperty("startedBy").GetProperty("label").GetString());
    }

    /// <summary>The list rows carry no host data (it is a detail-only field), and a hidden run's detail is the same 404 as a missing one.</summary>
    [Fact]
    public async Task List_CarriesNoHostData_AndAHiddenRunIs404()
    {
        var items = await ListAsync("Author", $"projectId={_projectA}");
        Assert.All(items, item => Assert.True(!item.TryGetProperty("ranOn", out var v) || v.ValueKind == JsonValueKind.Null));

        using var client = await _t.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/runs/{_hidden}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/runs/{Guid.NewGuid()}")).StatusCode);
    }

    private static (string Kind, string Label, bool IsRerun) Origin(IReadOnlyList<JsonElement> items, Guid runId)
    {
        var by = items.Single(i => i.GetProperty("runId").GetString() == runId.ToString()).GetProperty("startedBy");
        return (by.GetProperty("kind").GetString()!, by.GetProperty("label").GetString()!, by.GetProperty("isRerun").GetBoolean());
    }

    private async Task<IReadOnlyList<JsonElement>> ListAsync(string persona, string query, PersonaTenant? tenant = null)
    {
        using var client = await (tenant ?? _t).ClientAsync(_factory, persona);
        using var response = await client.GetAsync("/api/v1/runs?pageSize=200&" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private async Task<JsonElement> GetAsync(string persona, Guid runId)
    {
        using var client = await _t.ClientAsync(_factory, persona);
        using var response = await client.GetAsync($"/api/v1/runs/{runId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<object?> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync();
    }

    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters) => await ScalarAsync(sql, parameters);

    private static async Task<Guid> NewProjectAsync(PersonaTenant tenant, string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", tenant.TenantId), ("@N", $"origin-{label}-{id:N}"), ("@U", tenant.Users["Admin"]));
        return id;
    }

    private static Task AddMemberAsync(PersonaTenant tenant, Guid projectId, Guid userId, string roleName) =>
        ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", tenant.TenantId), ("@R", roleName));

    private sealed record Workflow(Guid WorkflowId, Guid VersionId);

    private static async Task<Workflow> NewWorkflowAsync(PersonaTenant tenant, Guid projectId, string name)
    {
        Guid w = Guid.NewGuid(), v = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, 'origin test', @U, SYSUTCDATETIME(), @P);
              INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
              VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@W", w), ("@T", tenant.TenantId), ("@N", $"{name} {w:N}"), ("@U", tenant.Users["Admin"]), ("@P", projectId), ("@V", v));
        return new Workflow(w, v);
    }

    private static async Task<Guid> NewTriggerAsync(Guid workflowId, string type, string configJson)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@I, @W, @Ty, @C, 1);",
            ("@I", id), ("@W", workflowId), ("@Ty", type), ("@C", configJson));
        return id;
    }

    private async Task<Guid> NewIntakeMessageAsync(Guid queueId)
    {
        (_definition, _connection, _intake) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (revision, message) = (Guid.NewGuid(), Guid.NewGuid());
        _intakeName = "origin-intake-" + _intake.ToString("N")[..8];
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, CONCAT(N'mb-', LOWER(LEFT(CONVERT(NVARCHAR(36), @D), 8))), N'Mailbox', N'imap', N'Mailbox', N'mail', @U);
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, CONCAT(N'inbox-', LEFT(CONVERT(NVARCHAR(36), @C), 8)), @U);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'mailbox:details', N'Mailbox', N'mailbox-intake', @U);
              INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, Folder, ProcessedAction, TargetKind, TargetQueueId, CreatedBy) VALUES (@I, @T, @P, @C, @N, N'Stopped', N'INBOX', N'Keyword', N'Queue', @Q, @U);
              INSERT INTO intake.Messages (MessageId, TenantId, ProjectId, IntakeId, UidValidity, Uid, State, ContentSha256, SenderDomain, SizeBytes, PayloadJson, StoredAt) VALUES (@M, @T, @P, @I, 1, 1, N'Stored', REPLICATE('a', 64), N'supplier.example', 10, N'{}', SYSUTCDATETIME());",
            ("@D", _definition), ("@C", _connection), ("@R", revision), ("@Q", queueId), ("@I", _intake), ("@N", _intakeName), ("@M", message), ("@T", _t.TenantId), ("@P", _projectA), ("@U", _t.Users["Admin"]));
        return message;
    }

    private static async Task<Guid> NewRunAsync(PersonaTenant tenant, Workflow wf, Guid? startedBy = null, Guid? trigger = null, Guid? rerunOf = null, Guid? intakeMessage = null, int minutesAgo = 1)
    {
        var runId = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt, StartedByUserId, RerunOfRunId, IntakeMessageId)
              VALUES (@R, @T, @V, @Trig, 'Completed', @Rs, DATEADD(minute, -@M, SYSUTCDATETIME()), SYSUTCDATETIME(), @By, @Re, @Im);",
            ("@R", runId), ("@T", tenant.TenantId), ("@V", wf.VersionId), ("@Trig", (object?)trigger ?? DBNull.Value), ("@Rs", runId.ToString()), ("@M", minutesAgo),
            ("@By", (object?)startedBy ?? DBNull.Value), ("@Re", (object?)rerunOf ?? DBNull.Value), ("@Im", (object?)intakeMessage ?? DBNull.Value));
        return runId;
    }

    private async Task AddHostAsync(Guid runId, int sequence, string reason, string? waitKind, string runnerId, string machine, string runAs) =>
        await ExecAsync(
            "INSERT INTO execution.RunExecutionHosts (RunId, Sequence, TenantId, RunnerId, MachineName, RunAsAccount, Reason, WaitKind) VALUES (@R, @S, @T, @I, @M, @A, @Re, @W);",
            ("@R", runId), ("@S", sequence), ("@T", _t.TenantId), ("@I", runnerId), ("@M", machine), ("@A", runAs), ("@Re", reason), ("@W", (object?)waitKind ?? DBNull.Value));
}
