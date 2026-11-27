// File: LinkTestData.cs
// Real-database seeding of project connection links for the Credential Broker's integration tests (build-project-connections D4, D9). Every row goes in through the LEGAL path the schema
// triggers allow for a host principal: the revision is inserted Pending with a requester, then moved to Approved by a different user, then the link's ApprovedRevisionId is set (maker-checker in
// the database, SE-P06). Two fresh users (maker and checker) are created per link, and the Credential asset a link names is created with exactly the frozen pair. Ids are always fresh; nothing is
// cleaned up, the same as every other fixture of this suite. Direct ADO.NET so assertions never trust the code under test to read its own work.

namespace AgentPlatform.CredentialBroker.Tests.TestSupport;

/// <summary>A seeded link.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="RevisionId">The revision (Approved when seeded approved).</param>
/// <param name="AssetId">The Credential asset the revision names, or null for a link with no login.</param>
public sealed record SeededLink(Guid LinkId, Guid RevisionId, Guid? AssetId);

/// <summary>Seeds project connection links, projects and credential-registry rows.</summary>
public static class LinkTestData
{
    /// <summary>Creates a project in a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <returns>The project id.</returns>
    public static async Task<Guid> SeedProjectAsync(Guid tenantId)
    {
        var project = Guid.NewGuid();
        var user = await NewUserAsync();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", project), ("@T", tenantId), ("@N", "link-" + project.ToString("N")), ("@U", user));
        return project;
    }

    /// <summary>Creates a user (not tied to a tenant: the link tables reference tenancy.Users by id only).</summary>
    /// <returns>The user id.</returns>
    public static async Task<Guid> NewUserAsync()
    {
        var user = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, N'Broker link test user');", ("@U", user), ("@E", $"u{user:N}@example.test"), ("@S", "sub-" + user.ToString("N")));
        return user;
    }

    /// <summary>Reads the Active revision's credential pair of a connection.</summary>
    /// <param name="connectionId">The connection.</param>
    /// <returns>The tenant and the pair (null pair when the revision has none).</returns>
    public static async Task<(Guid TenantId, string? TargetType, string? ScopeName)> ReadActivePairAsync(Guid connectionId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT c.TenantId, r.CredentialTargetType, r.CredentialScopeName FROM connectors.Connections c JOIN connectors.ConnectionRevisions r ON r.RevisionId = c.ActiveRevisionId WHERE c.ConnectionId = @C;";
        command.Parameters.AddWithValue("@C", connectionId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    /// <summary>Links a connection that already has its Active revision pointer, with the connection's own Active pair and everything allowed (what a carried-over link holds).</summary>
    /// <param name="connectionId">The connection (its Active revision decides the pair).</param>
    /// <param name="projectId">The project, or null for workflows outside a project.</param>
    /// <returns>The link.</returns>
    public static async Task<SeededLink> LinkActiveConnectionAsync(Guid connectionId, Guid? projectId)
    {
        var (tenant, targetType, scopeName) = await ReadActivePairAsync(connectionId);
        await using (var connection = await BrokerTestData.OpenAsync())
        {
            await using var existing = connection.CreateCommand();
            existing.CommandText = "SELECT TOP (1) LinkId, ApprovedRevisionId FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C AND RemovedAt IS NULL AND ((@P IS NULL AND ProjectId IS NULL) OR ProjectId = @P);";
            existing.Parameters.AddWithValue("@C", connectionId);
            existing.Parameters.Add("@P", System.Data.SqlDbType.UniqueIdentifier).Value = projectId is { } p ? p : DBNull.Value;
            await using var reader = await existing.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                return new SeededLink(reader.GetGuid(0), reader.GetGuid(1), null);
            }
        }

        return await SeedLinkAsync(tenant, connectionId, projectId, targetType, scopeName);
    }

    /// <summary>Seeds one link with one revision.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="projectId">The project, or null.</param>
    /// <param name="targetType">The frozen target type, or null for a link with no login.</param>
    /// <param name="scopeName">The frozen scope name, or null.</param>
    /// <param name="dataScope">All or Selected.</param>
    /// <param name="operations">The operation keys of a Selected revision.</param>
    /// <param name="assetProjectId">The project of the Credential asset the revision names (null = shared, tenant-level).</param>
    /// <param name="approved">True to approve it (as a second user) and point the link at it.</param>
    /// <returns>The link, its revision and its asset.</returns>
    public static async Task<SeededLink> SeedLinkAsync(
        Guid tenantId, Guid connectionId, Guid? projectId, string? targetType, string? scopeName, string dataScope = "All", string[]? operations = null, Guid? assetProjectId = null, bool approved = true)
    {
        var maker = await NewUserAsync();
        var checker = await NewUserAsync();
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        Guid? asset = null;
        if (targetType is not null && scopeName is not null)
        {
            asset = Guid.NewGuid();
            await ExecAsync(
                "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, @P, @N, 5, @Ty, @S);",
                ("@A", asset.Value), ("@T", tenantId), ("@P", assetProjectId), ("@N", "login-" + asset.Value.ToString("N")), ("@Ty", targetType), ("@S", scopeName));
        }

        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", link), ("@T", tenantId), ("@C", connectionId), ("@P", projectId), ("@U", maker));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, @Ty, @S, @D, @U);",
            ("@R", revision), ("@L", link), ("@T", tenantId), ("@A", asset), ("@Ty", targetType), ("@S", scopeName), ("@D", dataScope), ("@U", maker));
        foreach (var key in operations ?? Array.Empty<string>())
        {
            await ExecAsync("INSERT INTO connectors.ProjectConnectionLinkOperations (RevisionId, TenantId, OperationKey) VALUES (@R, @T, @K);", ("@R", revision), ("@T", tenantId), ("@K", key));
        }

        if (approved)
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", checker), ("@R", revision));
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", revision), ("@L", link));
        }

        return new SeededLink(link, revision, asset);
    }

    /// <summary>Seeds a Running run of a NEW workflow definition (in a project, or outside any) of an existing tenant, declaring the given scopes.</summary>
    /// <param name="baseRun">A seeded run whose tenant is reused.</param>
    /// <param name="projectId">The workflow definition's project, or null for a workflow outside a project.</param>
    /// <param name="declared">The credential scopes the new workflow version declares.</param>
    /// <returns>The new run.</returns>
    public static async Task<SeededRun> SeedProjectRunAsync(SeededRun baseRun, Guid? projectId, params AgentPlatform.CredentialBroker.Domain.ValueObjects.CredentialScope[] declared)
    {
        var user = await NewUserAsync();
        var workflow = Guid.NewGuid();
        var version = Guid.NewGuid();
        var run = Guid.NewGuid();
        await ExecAsync(@"
INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, ProjectId, Name, Description, CreatedBy, CreatedAt) VALUES (@W, @T, @P, @N, 'Seeded by the Credential Broker link tests', @U, SYSUTCDATETIME());
INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt) VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());
INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, NULL, 'Running', @D, SYSUTCDATETIME());",
            ("@W", workflow), ("@T", baseRun.TenantId), ("@P", projectId), ("@N", "link wf " + workflow.ToString("N")[..12]), ("@U", user), ("@V", version), ("@R", run), ("@D", "link-test-" + run.ToString("N")));
        foreach (var scope in declared)
        {
            await ExecAsync("INSERT INTO registry.CredentialScopeDeclarations (WorkflowVersionId, TargetType, ScopeName) VALUES (@V, @Ty, @S);", ("@V", version), ("@Ty", scope.TargetType), ("@S", scope.ScopeName));
        }

        return new SeededRun(baseRun.TenantId, version, run);
    }

    /// <summary>Adds a second, Pending revision to a link (a login or data change waiting for approval); the Approved revision stays in force.</summary>
    /// <param name="link">The link.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The new frozen target type.</param>
    /// <param name="scopeName">The new frozen scope name.</param>
    /// <returns>The pending revision id.</returns>
    public static async Task<Guid> AddPendingRevisionAsync(SeededLink link, Guid tenantId, string targetType, string scopeName)
    {
        var maker = await NewUserAsync();
        var asset = Guid.NewGuid();
        var revision = Guid.NewGuid();
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, NULL, @N, 5, @Ty, @S);",
            ("@A", asset), ("@T", tenantId), ("@N", "login-" + asset.ToString("N")), ("@Ty", targetType), ("@S", scopeName));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 2, N'ChangeLogin', N'Pending', @A, @Ty, @S, N'All', @U);",
            ("@R", revision), ("@L", link.LinkId), ("@T", tenantId), ("@A", asset), ("@Ty", targetType), ("@S", scopeName), ("@U", maker));
        return revision;
    }

    /// <summary>Removes a link (as a fresh user), the way DELETE does: RemovedAt and RemovedBy are set.</summary>
    /// <param name="linkId">The link.</param>
    public static async Task RemoveLinkAsync(Guid linkId)
    {
        var user = await NewUserAsync();
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedAt = SYSUTCDATETIME(), RemovedBy = @U WHERE LinkId = @L;", ("@U", user), ("@L", linkId));
    }

    /// <summary>Supersedes the Active revision of a connection and activates a new one with another pair (a login change on the connection, SE-P07).</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="newScopeName">The new scope name.</param>
    public static async Task ReplaceConnectionLoginAsync(Guid connectionId, string newScopeName)
    {
        var maker = await NewUserAsync();
        var checker = await NewUserAsync();
        var newRevision = Guid.NewGuid();
        await ExecAsync(@"
UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = (SELECT ActiveRevisionId FROM connectors.Connections WHERE ConnectionId = @C);
INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy)
SELECT @N, c.ConnectionId, c.TenantId, (SELECT MAX(RevisionNumber) + 1 FROM connectors.ConnectionRevisions WHERE ConnectionId = @C), N'Draft', o.BaseUrl, o.CredentialTargetType, @S, @A
FROM connectors.Connections c JOIN connectors.ConnectionRevisions o ON o.ConnectionId = c.ConnectionId AND o.Status = N'Superseded' AND o.RevisionNumber = (SELECT MAX(RevisionNumber) FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Superseded')
WHERE c.ConnectionId = @C;
UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @N;
UPDATE connectors.Connections SET ActiveRevisionId = @N WHERE ConnectionId = @C;",
            ("@C", connectionId), ("@N", newRevision), ("@S", newScopeName), ("@A", maker), ("@B", checker));
    }

    /// <summary>Registers a login pair in the tenant's registry for a project (or none).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (Browser, Relational or Mailbox).</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="projectId">The project the login was added for, or null for a tenant login.</param>
    public static async Task RegisterScopeAsync(Guid tenantId, string targetType, string scopeName, Guid? projectId)
    {
        var user = await NewUserAsync();
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId) VALUES (@T, @Ty, @S, @U, @P);",
            ("@T", tenantId), ("@Ty", targetType), ("@S", scopeName), ("@U", user), ("@P", projectId));
    }

    /// <summary>Inserts an email intake of a project on a connection: usage the carry-over (migration 0070) turns into a project link.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The intake's project.</param>
    /// <param name="connectionId">The connection the intake reads.</param>
    public static async Task SeedIntakeAsync(Guid tenantId, Guid projectId, Guid connectionId)
    {
        var user = await NewUserAsync();
        await ExecAsync(
            "INSERT INTO intake.Intakes (TenantId, ProjectId, ConnectionId, Name, Folder, ProcessedAction, TargetKind, TargetWorkflowId, CreatedBy) VALUES (@T, @P, @C, @N, N'INBOX', N'Keyword', N'Workflow', NEWID(), @U);",
            ("@T", tenantId), ("@P", projectId), ("@C", connectionId), ("@N", "intake-" + Guid.NewGuid().ToString("N")), ("@U", user));
    }

    /// <summary>Runs a migration script the way the migration tool does (batches split on GO lines, one connection). The script is global and idempotent.</summary>
    /// <param name="prefix">The file prefix, for example "0070_".</param>
    /// <remarks>Steps: (1) walk up from the test output folder to the folder holding the Migrations project; (2) read the one script with the prefix; (3) split on lines holding only GO and run each batch in order (300 s timeout).</remarks>
    public static async Task RunMigrationScriptAsync(string prefix)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema")))
        {
            dir = dir.Parent;
        }

        var folder = Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("The migrations folder was not found above the test output folder."), "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema");
        var text = await File.ReadAllTextAsync(Directory.GetFiles(folder, prefix + "*.sql").Single());
        var batches = System.Text.RegularExpressions.Regex.Split(text, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        await using var connection = await BrokerTestData.OpenAsync();
        foreach (var batch in batches.Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            command.CommandTimeout = 300;
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Runs one statement on the test database.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">The parameters (a null value is sent as DBNull).</param>
    public static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }
}
