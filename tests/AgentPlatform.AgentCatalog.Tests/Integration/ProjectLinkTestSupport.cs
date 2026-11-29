// File: ProjectLinkTestSupport.cs
// Shared arrange helpers for the project-connection-link SQL tests (migrations 0069 and 0070, build-project-connections A1 and A2). Every test builds its own tenant, users, projects
// and connections with unique ids, so the suite re-runs against the same database without cleanup. All statements are plain SQL that bypass every service, because these tests prove
// the rules hold in SQL Server itself. Workflow graphs are written through the registry's own GraphDocumentJsonMapper, so the stored JSON has the real serialized shape.

using AgentPlatform.WorkflowRegistry.Application.Mapping;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using Microsoft.Data.SqlClient;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>A tenant with a maker, a checker and two projects.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="Maker">The requesting user.</param>
/// <param name="Checker">The second user.</param>
/// <param name="ProjectA">First project.</param>
/// <param name="ProjectB">Second project.</param>
internal sealed record LinkWorld(Guid TenantId, Guid Maker, Guid Checker, Guid ProjectA, Guid ProjectB);

/// <summary>Arrange helpers for the link tables and the carry-over script.</summary>
internal static class ProjectLinkTestSupport
{
    /// <summary>The Published definition version each test connection's definition has (a tool that pins a connection must pin one).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Guid> DefinitionVersions = new();

    /// <summary>Takes a fixed tenant (Test Main by default), two fixed users and creates two uniquely named projects (removed by id when the test process ends).</summary>
    /// <param name="inTenant">The fixed tenant: null for Test Main, or the held Test Settings tenant for a class that holds it.</param>
    /// <returns>The world.</returns>
    public static async Task<LinkWorld> NewWorldAsync(Guid? inTenant = null)
    {
        var f = await NewFixtureAsync(inTenant);
        return new LinkWorld(f.TenantId, f.Maker, f.Checker, await CreateProjectAsync(f.TenantId, f.Maker), await CreateProjectAsync(f.TenantId, f.Maker));
    }

    /// <summary>Creates a connection with one revision carrying the given credential pair and activates it (unless <paramref name="activate"/> is false).</summary>
    /// <param name="w">The world.</param>
    /// <param name="targetType">Credential target type or null for none.</param>
    /// <param name="scope">Credential scope name or null for none (both or neither).</param>
    /// <param name="activate">True to activate the revision.</param>
    /// <param name="name">Connection name, or null for a unique one.</param>
    /// <returns>The connection id.</returns>
    /// <remarks>Steps: (1) definition with one Published version; (2) connection; (3) Draft revision with the pair; (4) activate by the checker.</remarks>
    public static async Task<Guid> NewConnectionWithPairAsync(LinkWorld w, string? targetType, string? scope, bool activate = true, string? name = null)
    {
        var d = await NewDefinitionAsync(w.TenantId, w.Maker);
        var definitionVersion = await NewVersionAsync(w.TenantId, d, w.Maker);
        await PublishVersionAsync(definitionVersion, w.Checker);
        var c = await NewConnectionAsync(w.TenantId, d, w.Maker);
        DefinitionVersions[c] = definitionVersion;
        if (name is not null)
        {
            await ExecAsync("UPDATE connectors.Connections SET Name = @N WHERE ConnectionId = @C;", ("@N", name), ("@C", c));
        }

        var r = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', @CT, @CS, @A);",
            ("@R", r), ("@C", c), ("@T", w.TenantId), ("@CT", targetType), ("@CS", scope), ("@A", w.Maker));
        if (activate)
        {
            await ActivateRevisionAsync(r, w.Checker);
        }

        return c;
    }

    /// <summary>Inserts a Credential asset.</summary>
    /// <param name="tenantId">Tenant.</param>
    /// <param name="projectId">Project or null for tenant-level.</param>
    /// <param name="targetType">Pair target type.</param>
    /// <param name="scope">Pair scope name.</param>
    /// <param name="createdAt">Creation time (to order "oldest").</param>
    /// <param name="name">Asset name or null for a unique one.</param>
    /// <returns>The asset id.</returns>
    public static async Task<Guid> NewCredentialAssetAsync(Guid tenantId, Guid? projectId, string targetType, string scope, DateTime? createdAt = null, string? name = null)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CreatedAt) VALUES (@I, @T, @P, @N, 5, @CT, @CS, @At);",
            ("@I", id), ("@T", tenantId), ("@P", projectId), ("@N", name ?? "login-" + id.ToString("N")), ("@CT", targetType), ("@CS", scope), ("@At", createdAt ?? DateTime.UtcNow));
        return id;
    }

    /// <summary>Inserts a live link row (Requested origin, created by the maker).</summary>
    /// <param name="w">The world.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="projectId">Project or null.</param>
    /// <returns>The link id.</returns>
    public static async Task<Guid> NewLinkAsync(LinkWorld w, Guid connectionId, Guid? projectId)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", id), ("@T", w.TenantId), ("@C", connectionId), ("@P", projectId), ("@U", w.Maker));
        return id;
    }

    /// <summary>The SQL of a Pending revision insert (parameters: @R revision, @L link, @T tenant, @N number, @Kind, @Asset, @CT, @CS, @Scope, @U requester).</summary>
    public const string InsertPendingSql =
        "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, @N, @Kind, N'Pending', @Asset, @CT, @CS, @Scope, @U);";

    /// <summary>Inserts a Pending revision of a link.</summary>
    /// <param name="w">The world.</param>
    /// <param name="linkId">The link.</param>
    /// <param name="number">Revision number.</param>
    /// <param name="assetId">The login asset, or null for none.</param>
    /// <param name="targetType">Frozen target type (null with a null asset).</param>
    /// <param name="scope">Frozen scope name.</param>
    /// <param name="dataScope">All or Selected.</param>
    /// <param name="kind">Change kind.</param>
    /// <returns>The revision id.</returns>
    public static async Task<Guid> NewPendingRevisionAsync(LinkWorld w, Guid linkId, int number = 1, Guid? assetId = null, string? targetType = null, string? scope = null, string dataScope = "All", string kind = "Create")
    {
        var id = Guid.NewGuid();
        await ExecAsync(InsertPendingSql, PendingParameters(w, id, linkId, number, assetId, targetType, scope, dataScope, kind));
        return id;
    }

    /// <summary>The parameter list for <see cref="InsertPendingSql"/>.</summary>
    public static (string Name, object? Value)[] PendingParameters(LinkWorld w, Guid revisionId, Guid linkId, int number = 1, Guid? assetId = null, string? targetType = null, string? scope = null, string dataScope = "All", string kind = "Create") =>
        new (string, object?)[]
        {
            ("@R", revisionId), ("@L", linkId), ("@T", w.TenantId), ("@N", number), ("@Kind", kind), ("@Asset", assetId), ("@CT", targetType), ("@CS", scope), ("@Scope", dataScope), ("@U", w.Maker),
        };

    /// <summary>Approves a Pending revision as the checker.</summary>
    /// <param name="w">The world.</param>
    /// <param name="revisionId">The revision.</param>
    public static Task ApproveAsync(LinkWorld w, Guid revisionId) =>
        ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @D, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@D", w.Checker), ("@R", revisionId));

    /// <summary>Creates a tool (one Draft version) pinned to a connection through ConnectionId.</summary>
    /// <param name="w">The world.</param>
    /// <param name="connectionId">The connection.</param>
    /// <returns>Tool id and tool version id.</returns>
    public static async Task<(Guid ToolId, Guid ToolVersionId)> NewToolOnConnectionAsync(LinkWorld w, Guid connectionId)
    {
        var tool = await NewToolAsync(w.TenantId);
        var version = await InsertToolVersionAsync(tool, w.Maker, DefinitionVersions[connectionId], connectionId, "list_items", "definition");
        return (tool, version);
    }

    /// <summary>Creates an agent with one Draft version pinning the given tool versions.</summary>
    /// <param name="w">The world.</param>
    /// <param name="toolVersions">Tool versions to pin.</param>
    /// <returns>Agent id and agent version id.</returns>
    public static async Task<(Guid AgentId, Guid AgentVersionId)> NewAgentWithToolsAsync(LinkWorld w, params Guid[] toolVersions)
    {
        var agentId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Agents (AgentId, TenantId, Name, OwnerUserId) VALUES (@A, @T, @N, @U);", ("@A", agentId), ("@T", w.TenantId), ("@N", FixedTestData.UniqueName("agent")), ("@U", w.Maker));
        TrackAgent(agentId);
        await ExecAsync(
            "INSERT INTO agents.AgentVersions (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, MaxIterations, MaxContextTokens, AuthoredBy) VALUES (@V, @A, 1, 'Draft', 'x', 5, 1000, @U);",
            ("@V", versionId), ("@A", agentId), ("@U", w.Maker));
        foreach (var tv in toolVersions)
        {
            await ExecAsync("INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@V, @T);", ("@V", versionId), ("@T", tv));
        }

        return (agentId, versionId);
    }

    /// <summary>Builds a graph with one node of the given type and a terminal node, with the pin text written exactly as given.</summary>
    /// <param name="nodeType">agent.invoke or tool.run.</param>
    /// <param name="propertyName">AgentVersionId or ToolVersionId.</param>
    /// <param name="pinText">The pin as the client sent it (any Guid.TryParse form).</param>
    /// <returns>The graph.</returns>
    public static WorkflowGraphDocument PinGraph(string nodeType, string propertyName, string pinText) =>
        new("n1",
            new[]
            {
                new GraphNode("n1", nodeType, "pin", new Dictionary<string, string> { [propertyName] = pinText }),
                new GraphNode("end", "terminal", "End", new Dictionary<string, string>()),
            },
            new[] { new GraphEdge("e1", "n1", "end", EdgeConditionType.Always) });

    /// <summary>Inserts a workflow definition and one version whose graph is serialized by the registry's own mapper.</summary>
    /// <param name="w">The world.</param>
    /// <param name="projectId">Project or null for "outside a project".</param>
    /// <param name="graph">The graph; null stores an empty object.</param>
    /// <param name="status">Version status (Draft or Promoted).</param>
    /// <param name="deleted">True to soft-delete the definition.</param>
    /// <returns>Workflow id and version id.</returns>
    public static async Task<(Guid WorkflowId, Guid VersionId)> NewWorkflowAsync(LinkWorld w, Guid? projectId, WorkflowGraphDocument? graph, string status = "Draft", bool deleted = false)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, ProjectId) VALUES (@W, @T, @N, @U, @P);",
            ("@W", workflowId), ("@T", w.TenantId), ("@N", FixedTestData.UniqueName("wf")), ("@U", w.Maker), ("@P", projectId));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) VALUES (@V, @W, 1, @G, 0x00, 'Draft', @U);",
            ("@V", versionId), ("@W", workflowId), ("@G", graph is null ? "{}" : GraphDocumentJsonMapper.ToJson(graph)), ("@U", w.Maker));
        if (status != "Draft")
        {
            await ExecAsync("UPDATE registry.WorkflowVersions SET Status = @S WHERE WorkflowVersionId = @V;", ("@S", status), ("@V", versionId));
        }

        if (deleted)
        {
            await ExecAsync("UPDATE registry.WorkflowDefinitions SET DeletedAt = SYSUTCDATETIME(), DeletedBy = @U WHERE WorkflowId = @W;", ("@U", w.Maker), ("@W", workflowId));
        }

        return (workflowId, versionId);
    }

    /// <summary>Inserts a Running run of a workflow version (a non-terminal run keeps the version in the carry-over's scope).</summary>
    /// <param name="w">The world.</param>
    /// <param name="versionId">The workflow version.</param>
    /// <param name="status">Run status.</param>
    public static Task NewRunOfAsync(LinkWorld w, Guid versionId, string status = "Running")
    {
        var runId = Guid.NewGuid();
        return ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, @S, @D, SYSUTCDATETIME());",
            ("@R", runId), ("@T", w.TenantId), ("@V", versionId), ("@S", status), ("@D", "plink-test-" + runId.ToString("N")));
    }

    /// <summary>Declares a credential scope for a workflow version.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="targetType">Target type.</param>
    /// <param name="scope">Scope name.</param>
    public static Task DeclareScopeAsync(Guid versionId, string targetType, string scope) =>
        ExecAsync("INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) VALUES (@V, @T, @S);", ("@V", versionId), ("@T", targetType), ("@S", scope));

    /// <summary>Inserts an email intake of a project on a connection.</summary>
    /// <param name="w">The world.</param>
    /// <param name="projectId">The project.</param>
    /// <param name="connectionId">The mailbox connection.</param>
    public static Task NewIntakeAsync(LinkWorld w, Guid projectId, Guid connectionId) =>
        ExecAsync(
            "INSERT INTO intake.Intakes (TenantId, ProjectId, ConnectionId, Name, Folder, ProcessedAction, TargetKind, TargetWorkflowId, CreatedBy) VALUES (@T, @P, @C, @N, N'INBOX', N'Keyword', N'Workflow', NEWID(), @U);",
            ("@T", w.TenantId), ("@P", projectId), ("@C", connectionId), ("@N", FixedTestData.UniqueName("intake")), ("@U", w.Maker));

    /// <summary>Locates a migration script in the repository by its file prefix.</summary>
    /// <param name="prefix">For example "0070_".</param>
    /// <returns>The full path.</returns>
    /// <remarks>Steps: (1) walk up from the test output folder to the repository root (the folder holding the Migrations project); (2) find the one script with the prefix.</remarks>
    public static string FindMigrationScript(string prefix)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
        {
            throw new DirectoryNotFoundException("The migrations folder was not found above the test output folder.");
        }

        var folder = Path.Combine(dir.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema");
        return Directory.GetFiles(folder, prefix + "*.sql").Single();
    }

    /// <summary>Runs a migration script the way the migration tool does: batches split on GO lines, on ONE connection so session settings carry over.</summary>
    /// <param name="prefix">The file prefix, for example "0070_".</param>
    /// <remarks>Steps: (1) read the script; (2) split on lines holding only GO; (3) execute each batch in order on one connection (300 s timeout).</remarks>
    public static async Task RunMigrationScriptAsync(string prefix)
    {
        var text = await File.ReadAllTextAsync(FindMigrationScript(prefix));
        var batches = System.Text.RegularExpressions.Regex.Split(text, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        foreach (var batch in batches.Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            command.CommandTimeout = 300;
            await command.ExecuteNonQueryAsync();
        }
    }
}
