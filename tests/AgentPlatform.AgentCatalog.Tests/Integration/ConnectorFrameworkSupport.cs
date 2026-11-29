// File: ConnectorFrameworkSupport.cs
// Shared arrange helpers for the connector framework SQL tests (migration 0045). Every test creates its own tenant and users
// with unique ids, so the suite re-runs against the same database without cleanup. All statements are plain SQL that
// bypass every service, because these tests prove the rules hold in SQL Server itself.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>A tenant with two users: the maker (author) and the checker (publisher / activator).</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="Maker">The user who authors.</param>
/// <param name="Checker">The second user who publishes or activates.</param>
internal sealed record ConnectorFixture(Guid TenantId, Guid Maker, Guid Checker);

/// <summary>Arrange and assert helpers for the 0045 tables.</summary>
internal static class ConnectorFrameworkSupport
{
    /// <summary>A 64-character lower-case hex string standing in for a manifest hash.</summary>
    public static readonly string Sha = new('a', 64);

    /// <summary>Takes a fixed tenant (Test Main by default) and two fixed users.</summary>
    /// <param name="inTenant">The fixed tenant to use: null for Test Main, <see cref="FixedTestData.AcmeCorp"/> for a foreign tenant that only probes, or <see cref="FixedTestData.TestSettings"/> when the caller holds its lock and the tenant keeps durable rows.</param>
    /// <returns>The fixture.</returns>
    public static async Task<ConnectorFixture> NewFixtureAsync(Guid? inTenant = null)
    {
        var tenant = await TenantAsync(inTenant);
        return new(tenant, UserFor(tenant, 0), UserFor(tenant, 1));
    }

    /// <summary>Runs a statement that must be refused and returns the SQL error.</summary>
    /// <param name="sql">The parameterized statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The SqlException.</returns>
    public static async Task<SqlException> FailsAsync(string sql, params (string Name, object? Value)[] parameters) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(sql, parameters));

    /// <summary>Inserts a definition with a unique key.</summary>
    /// <param name="tenantId">Owning tenant.</param>
    /// <param name="createdBy">Creator.</param>
    /// <returns>The definition id.</returns>
    public static async Task<Guid> NewDefinitionAsync(Guid tenantId, Guid createdBy)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'HttpApi', N'generic', N'Test definition', N'globe', @U);",
            ("@D", id), ("@T", tenantId), ("@K", FixedTestData.UniqueName("d")), ("@U", createdBy));
        return id;
    }

    /// <summary>Inserts a Draft definition version.</summary>
    /// <param name="tenantId">Owning tenant.</param>
    /// <param name="definitionId">The definition.</param>
    /// <param name="author">Author.</param>
    /// <param name="number">Version number.</param>
    /// <param name="manifest">Manifest JSON.</param>
    /// <returns>The version id.</returns>
    public static async Task<Guid> NewVersionAsync(Guid tenantId, Guid definitionId, Guid author, int number = 1, string manifest = "{\"operations\":[]}")
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@V, @D, @T, @N, N'Draft', @M, @A);",
            ("@V", id), ("@D", definitionId), ("@T", tenantId), ("@N", number), ("@M", manifest), ("@A", author));
        return id;
    }

    /// <summary>Publishes a Draft version as <paramref name="publisher"/>.</summary>
    /// <param name="versionId">The version.</param>
    /// <param name="publisher">The publishing user.</param>
    public static Task PublishVersionAsync(Guid versionId, Guid publisher) =>
        ExecAsync(
            "UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @P, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;",
            ("@P", publisher), ("@H", Sha), ("@V", versionId));

    /// <summary>Creates a definition with one Published version authored by the maker and published by the checker.</summary>
    /// <param name="f">The fixture.</param>
    /// <returns>Definition id and published version id.</returns>
    public static async Task<(Guid DefinitionId, Guid VersionId)> PublishedDefinitionAsync(ConnectorFixture f)
    {
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var v = await NewVersionAsync(f.TenantId, d, f.Maker);
        await PublishVersionAsync(v, f.Checker);
        return (d, v);
    }

    /// <summary>Inserts a connection (no Active revision yet).</summary>
    /// <param name="tenantId">Owning tenant.</param>
    /// <param name="definitionId">The definition.</param>
    /// <param name="createdBy">Creator.</param>
    /// <returns>The connection id.</returns>
    public static async Task<Guid> NewConnectionAsync(Guid tenantId, Guid definitionId, Guid createdBy)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", id), ("@T", tenantId), ("@D", definitionId), ("@N", FixedTestData.UniqueName("conn")), ("@U", createdBy));
        return id;
    }

    /// <summary>Inserts a Draft connection revision.</summary>
    /// <param name="tenantId">Owning tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="author">Author.</param>
    /// <param name="number">Revision number.</param>
    /// <returns>The revision id.</returns>
    public static async Task<Guid> NewRevisionAsync(Guid tenantId, Guid connectionId, Guid author, int number = 1)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, AuthoredBy) VALUES (@R, @C, @T, @N, N'Draft', N'https://api.example.test/v1', @A);",
            ("@R", id), ("@C", connectionId), ("@T", tenantId), ("@N", number), ("@A", author));
        return id;
    }

    /// <summary>Activates a Draft revision as <paramref name="activator"/> (the caller makes sure no other revision is Active).</summary>
    /// <param name="revisionId">The revision.</param>
    /// <param name="activator">The activating user.</param>
    public static Task ActivateRevisionAsync(Guid revisionId, Guid activator) =>
        ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;",
            ("@U", activator), ("@R", revisionId));

    /// <summary>Makes sure the HttpApi 'definition' operation exists, as the Runner's registrar will once it ships (tests insert it by hand).</summary>
    /// <remarks>
    /// Steps: (1) HttpApi registry row and 'request' operation via the shared seed; (2) insert the 'definition' operation when missing;
    /// (3) ignore a duplicate-key race with a parallel test.
    /// </remarks>
    public static async Task EnsureDefinitionOperationAsync()
    {
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(ConnectionString);
        try
        {
            await ExecAsync(@"
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, CredentialScopeHint, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
    VALUES (N'HttpApi', N'definition', N'Definition operation', N'Definitions', N'Test arrange row standing in for the Runner-registered definition operation.', N'{}', N'{}', N'Read', NULL, N'Normal', N'Available', N'1.0.0', 20, 1, N'Builtin');");
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            // A parallel test inserted it first; the wanted state exists.
        }
    }

    /// <summary>Creates a tool row in the tenant.</summary>
    /// <param name="tenantId">Owning tenant.</param>
    /// <returns>The tool id.</returns>
    public static async Task<Guid> NewToolAsync(Guid tenantId)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO agents.Tools (ToolId, TenantId, Name, Description) VALUES (@I, @T, @N, N'a tool');", ("@I", id), ("@T", tenantId), ("@N", FixedTestData.UniqueName("t")));
        TrackTool(id);
        return id;
    }

    /// <summary>Inserts a Draft tool version with the given pin columns and returns its id; a SqlException from the database is left to the caller.</summary>
    /// <param name="toolId">The tool.</param>
    /// <param name="author">Author.</param>
    /// <param name="definitionVersionId">Pinned definition version, or null.</param>
    /// <param name="connectionId">Pinned connection, or null.</param>
    /// <param name="definitionOperationKey">Operation key inside the definition, or null.</param>
    /// <param name="connectorOperationKey">Catalog operation key ('definition' for definition tools, 'request' for legacy).</param>
    /// <param name="sideEffect">ReadOnly or Write.</param>
    /// <param name="config">OperationConfigJson.</param>
    /// <param name="cap">Tool-level record cap, or null.</param>
    /// <returns>The tool version id.</returns>
    public static async Task<Guid> InsertToolVersionAsync(
        Guid toolId, Guid author, Guid? definitionVersionId, Guid? connectionId, string? definitionOperationKey,
        string? connectorOperationKey, string sideEffect = "ReadOnly", string config = "{}", int? cap = null)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO agents.ToolVersions (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, ConnectorOperationKey, OperationConfigJson, InputSchemaJson, SideEffect, AuthoredBy,
                                               ConnectorDefinitionVersionId, ConnectionId, DefinitionOperationKey, MaxRecordsPerCall)
              VALUES (@I, @Tool, 1, 'Draft', 'HttpApi', @Op, @Cfg, '{}', @Se, @A, @Dv, @Cn, @Dk, @Cap);",
            ("@I", id), ("@Tool", toolId), ("@Op", connectorOperationKey), ("@Cfg", config), ("@Se", sideEffect), ("@A", author),
            ("@Dv", definitionVersionId), ("@Cn", connectionId), ("@Dk", definitionOperationKey), ("@Cap", cap));
        return id;
    }

    /// <summary>Creates a run (workflow definition, version and RunHistory row) in the tenant.</summary>
    /// <param name="tenantId">Owning tenant.</param>
    /// <param name="userId">Author of the workflow.</param>
    /// <returns>The run id.</returns>
    public static async Task<Guid> NewRunAsync(Guid tenantId, Guid userId)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@W, @T, @N, @U);", ("@W", workflowId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("wf")), ("@U", userId));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) VALUES (@V, @W, 1, '{}', 0x00, 'Draft', @U);", ("@V", versionId), ("@W", workflowId), ("@U", userId));
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, 'Running', @D, SYSUTCDATETIME());", ("@R", runId), ("@T", tenantId), ("@V", versionId), ("@D", "cfw-test-" + runId.ToString("N")));
        // Removed by id when the test process ends, newest first (an artifact that refers to the run is removed before it; a row SQL still protects stays, with its "tst-" workflow name).
        TrackCleanup("DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId = @W;", ("@W", workflowId));
        TrackCleanup("DELETE FROM registry.WorkflowVersions WHERE WorkflowVersionId = @V;", ("@V", versionId));
        TrackCleanup("DELETE FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId));
        return runId;
    }

    /// <summary>Inserts a Pending artifact row for the run.</summary>
    /// <param name="tenantId">Artifact tenant.</param>
    /// <param name="projectId">Artifact project or null.</param>
    /// <param name="runId">The run.</param>
    /// <returns>The artifact id.</returns>
    public static async Task<Guid> NewPendingArtifactAsync(Guid tenantId, Guid? projectId, Guid runId)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO artifacts.Artifacts (ArtifactId, TenantId, ProjectId, RunId, NodeKey, SizeBytes, RecordCount, ExpiresAt) VALUES (@A, @T, @P, @R, NEWID(), 1000, 10, DATEADD(DAY, 30, SYSUTCDATETIME()));",
            ("@A", id), ("@T", tenantId), ("@P", projectId), ("@R", runId));
        TrackCleanup("DELETE FROM artifacts.Artifacts WHERE ArtifactId = @A;", ("@A", id));
        return id;
    }

    /// <summary>Commits a Pending artifact with test crypto metadata.</summary>
    /// <param name="artifactId">The artifact.</param>
    public static Task CommitArtifactAsync(Guid artifactId) =>
        ExecAsync(
            "UPDATE artifacts.Artifacts SET State = N'Committed', KekId = N'k1', WrappedDek = 0x01, DekNonce = 0x000102030405060708090A0B, ContentNonce = 0x0B0A09080706050403020100, CiphertextSha256 = @H WHERE ArtifactId = @A;",
            ("@H", Sha), ("@A", artifactId));
}
