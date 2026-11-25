// File: CatalogTestSupport.cs
// Shared setup for the Agent Catalog integration tests. Everything is real: the real SQL Server
// database, the real SQL stores, the real services. Only the ambient seams a host normally supplies are
// small test implementations: the caller accessor, the tenant accessor, a permission checker holding a
// fixed code set per test user (the HTTP-level tests in the Gateway suite use the real database
// personas), and a project validator that asks the real projects.Projects table.
// The connection string comes from TestDatabase (the AGENTPLATFORM_TEST_DATABASE variable, see CLAUDE.md,
// "Isolation recipe"), like every integration test in this repository.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Database access, seeding and service wiring for the catalog integration tests.</summary>
internal static class CatalogTestSupport
{
    /// <summary>The local SQL Server database every integration test in this repository uses (see TestDatabase).</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>A connector type seeded by the dev seed script.</summary>
    public const string Connector = "HttpApi";

    /// <summary>The permission codes of the Author persona.</summary>
    public static readonly string[] AuthorCodes = { "agents.view", "agents.manage", "tools.manage" };

    /// <summary>The permission codes of the Approver persona.</summary>
    public static readonly string[] ApproverCodes = { "agents.view", "agents.publish", "tools.publish" };

    /// <summary>The permission codes of the Admin persona.</summary>
    public static readonly string[] AdminCodes = { "agents.view", "agents.manage", "agents.publish", "tools.manage", "tools.publish", "tools.archive" };

    /// <summary>The row version a publish sends when the caller cannot see the version (a foreign or missing id): well formed, never current.</summary>
    public const string UnknownRowVersion = "0000000000000000";

    /// <summary>
    /// Runs a database step again when SQL Server chose it as a deadlock victim (1205) or it hit its command timeout (-2), up to four attempts.
    /// Steps: (1) run the step; (2) on 1205 or a timeout, wait a growing delay and run it again; (3) any other error, and the fourth failure, go through.
    /// Safe for the single autocommit statements the helpers run: a victim or timed-out statement was rolled back whole, so nothing is applied twice.
    /// (build-test-stability: the catalog classes that arrange rows on the shared test database were deadlock victims, or timed out, when other suites
    /// and branches wrote to the same tables at the same time; nothing in their subject is about those arrange statements.)
    /// </summary>
    /// <typeparam name="T">The step's result.</typeparam>
    /// <param name="step">The statement to run.</param>
    /// <returns>The step's result.</returns>
    public static async Task<T> RetryOnContentionAsync<T>(Func<Task<T>> step)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await step();
            }
            catch (SqlException ex) when (attempt < 4 && (ex.Number == 1205 || ex.Number == -2))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt));
            }
        }
    }

    /// <summary>Runs a non-query statement (retried on deadlock or timeout, see <see cref="RetryOnContentionAsync{T}"/>).</summary>
    public static Task ExecAsync(string sql, params (string Name, object? Value)[] parameters) =>
        RetryOnContentionAsync(async () =>
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 120;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync();
            return 0;
        });

    /// <summary>Runs a single-value query and returns the value converted to a long (retried on deadlock or timeout, see <see cref="RetryOnContentionAsync{T}"/>).</summary>
    public static Task<long> ScalarAsync(string sql, params (string Name, object? Value)[] parameters) =>
        RetryOnContentionAsync(async () =>
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 120;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return Convert.ToInt64(await command.ExecuteScalarAsync());
        });

    /// <summary>Creates a throwaway tenant and the connector row the tests rely on.</summary>
    public static async Task<Guid> CreateTenantAsync()
    {
        var tenantId = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'US');", ("@T", tenantId), ("@N", $"AgentCatalogTests {tenantId:N}"));
        // The HttpApi connector registers itself at Runner start in real life; arrange its row and 'request' operation here.
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(ConnectionString);
        return tenantId;
    }

    /// <summary>Creates a throwaway user.</summary>
    public static async Task<Guid> CreateUserAsync()
    {
        var userId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, 'AgentCatalog Test User');",
            ("@U", userId), ("@E", $"{userId:N}@agentcatalog.tests.local"), ("@S", $"agentcatalog-test-{userId:N}"));
        return userId;
    }

    /// <summary>Creates a project in the tenant, owned by <paramref name="createdBy"/>.</summary>
    public static async Task<Guid> CreateProjectAsync(Guid tenantId, Guid createdBy)
    {
        var projectId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);",
            ("@P", projectId), ("@T", tenantId), ("@N", $"proj-{projectId:N}"), ("@U", createdBy));
        return projectId;
    }

    /// <summary>A valid tool draft; a Write tool or a credential scope makes agent publishing subject to maker-checker.</summary>
    public static ToolDraft ToolDraft(bool write = false, string? scope = null, string connector = Connector, string config = "{\"url\":\"https://example.test/api\"}") =>
        new(connector, config, "{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"}}}",
            write ? ToolSideEffect.Write : ToolSideEffect.ReadOnly,
            scope is null ? null : "HttpApi",
            scope);

    /// <summary>A valid agent draft pinning the given tool versions.</summary>
    public static AgentDraft AgentDraft(params Guid[] toolVersionIds) =>
        new("You are a careful assistant.", "standard", 10, 8000, toolVersionIds);

    /// <summary>Test caller accessor.</summary>
    private sealed class FixedCaller : ICallerContextAccessor
    {
        /// <summary>Creates a caller accessor fixed to one user.</summary>
        /// <param name="userId">The user id every call reports.</param>
        public FixedCaller(Guid userId) => CurrentUserId = userId;

        public Guid CurrentUserId { get; }
    }

    /// <summary>Test tenant accessor.</summary>
    private sealed class FixedTenant : ITenantContextAccessor
    {
        /// <summary>Creates a tenant accessor fixed to one tenant.</summary>
        /// <param name="tenantId">The tenant id every call reports.</param>
        public FixedTenant(Guid tenantId) => Current = new TenantId(tenantId);

        public TenantId Current { get; }
    }

    /// <summary>Permission checker holding a fixed code set.</summary>
    private sealed class FixedPermissions : IPermissionChecker
    {
        private readonly HashSet<string> _codes;

        /// <summary>Creates a checker that grants exactly the given codes.</summary>
        /// <param name="codes">The permission codes held.</param>
        public FixedPermissions(IEnumerable<string> codes) => _codes = new HashSet<string>(codes);

        /// <summary>True when the code is in the fixed set; tenant and user are ignored.</summary>
        /// <param name="tenantId">Ignored.</param>
        /// <param name="userId">Ignored.</param>
        /// <param name="permissionCode">The code asked about.</param>
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(_codes.Contains(permissionCode));
    }

    /// <summary>Project validator over the real projects.Projects table, scoped to a tenant.</summary>
    private sealed class SqlProjectValidator : IProjectValidator
    {
        private readonly Guid _tenantId;

        /// <summary>Creates a validator scoped to one tenant.</summary>
        /// <param name="tenantId">The tenant a project must belong to.</param>
        public SqlProjectValidator(Guid tenantId) => _tenantId = tenantId;

        /// <summary>True when the project exists in the real projects.Projects table under the validator's tenant.</summary>
        /// <param name="projectId">The project id to look up.</param>
        public async Task<bool> ProjectExistsAsync(Guid projectId) =>
            await ScalarAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P AND TenantId = @T;", ("@P", projectId), ("@T", _tenantId)) > 0;
    }

    /// <summary>Everything a test needs to act as one user in one tenant.</summary>
    public sealed record Actor(Guid TenantId, Guid UserId, IAgentCatalogWriter Agents, IToolCatalogWriter Tools, IAgentCatalogReader AgentReader, IToolCatalogReader ToolReader);

    /// <summary>Builds the real services for a caller holding <paramref name="codes"/>.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <param name="limits">Optional limits; defaults apply when null.</param>
    /// <param name="engines">A stand-in engine source for the tool store's pin validation (so a test does not depend on which engines a Runner registered in a shared database); null uses the real catalog source.</param>
    public static Actor ActAs(Guid tenantId, Guid userId, IEnumerable<string> codes, AgentCatalogLimits? limits = null, AgentPlatform.AgentCatalog.Application.Connectors.IRegisteredEngineSource? engines = null)
    {
        limits ??= new AgentCatalogLimits();
        var agentStore = new SqlAgentCatalogStore(ConnectionString);
        var toolStore = new SqlToolCatalogStore(ConnectionString, engines);
        var validation = new CatalogValidation(limits);
        var projects = new SqlProjectValidator(tenantId);
        var guard = new CatalogCallerGuard(new FixedTenant(tenantId), new FixedCaller(userId), new FixedPermissions(codes), NullLogger<CatalogCallerGuard>.Instance);
        return new Actor(
            tenantId,
            userId,
            new AgentCatalogWriter(agentStore, projects, guard, validation, limits, SettingsService(limits), NullLogger<AgentCatalogWriter>.Instance),
            new ToolCatalogWriter(toolStore, projects, guard, validation, NullLogger<ToolCatalogWriter>.Instance),
            new AgentCatalogReader(agentStore),
            new ToolCatalogReader(toolStore));
    }

    /// <summary>Builds the real agent template service (real stores, real writers, real engine source unless one is given) for a caller holding <paramref name="codes"/>.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <param name="engines">A stand-in engine source (tests of availability); null uses the real SqlRegisteredEngineSource.</param>
    /// <returns>The service.</returns>
    public static AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService TemplatesFor(
        Guid tenantId, Guid userId, IEnumerable<string> codes, AgentPlatform.AgentCatalog.Application.Connectors.IRegisteredEngineSource? engines = null)
    {
        var codeList = codes.ToArray();
        var limits = new AgentCatalogLimits();
        // The same stand-in source (when given) also drives the tool store's pin validation, so a connection template test does not depend on which engines a Runner registered in the shared database.
        var actor = ActAs(tenantId, userId, codeList, limits, engines);
        return new AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService(
            GuardFor(tenantId, userId, codeList),
            engines ?? new SqlRegisteredEngineSource(ConnectionString),
            actor.Agents, actor.Tools, actor.ToolReader, SettingsService(limits), new CatalogValidation(limits), limits,
            NullLogger<AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService>.Instance,
            ConnectionToolsFor(tenantId, userId, codeList, limits, actor));
    }

    /// <summary>Builds the real connection-tools half of the template service over the real stores, with the tool writer of <paramref name="actor"/>.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <param name="limits">The catalog limits.</param>
    /// <param name="actor">The actor whose tool writer and reader are used.</param>
    /// <returns>The service.</returns>
    public static AgentPlatform.AgentCatalog.Application.Templates.TemplateConnectionToolService ConnectionToolsFor(
        Guid tenantId, Guid userId, IEnumerable<string> codes, AgentCatalogLimits limits, Actor actor)
    {
        var connections = new SqlConnectionStore(ConnectionString);
        var definitions = new SqlConnectorDefinitionStore(ConnectionString);
        var draftTools = new AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionDraftToolService(
            connections, definitions, actor.Tools, GuardFor(tenantId, userId, codes),
            NullLogger<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionDraftToolService>.Instance);
        return new AgentPlatform.AgentCatalog.Application.Templates.TemplateConnectionToolService(
            connections, definitions, draftTools, actor.Tools, actor.ToolReader, new SqlSecureTextAssetCheck(ConnectionString), limits,
            NullLogger<AgentPlatform.AgentCatalog.Application.Templates.TemplateConnectionToolService>.Instance);
    }

    /// <summary>Arranges the runtime-registered Documents connector and its Available read_document operation, as the Runner's registrar writes them.</summary>
    /// <remarks>Steps: insert the registry row (Source Builtin, EngineType Documents) and the operation (Available, Read) when absent; ignore a duplicate-key race.</remarks>
    public static async Task EnsureDocumentsReadOperationAsync()
    {
        try
        {
            await ExecAsync(@"
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorRegistry WHERE ConnectorType = N'Documents')
    INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
    VALUES (NEWID(), N'Documents', N'Documents', N'1.0.0', N'Documents', N'Builtin');
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'Documents' AND OperationKey = N'read_document')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
    VALUES (N'Documents', N'read_document', N'Read document', N'Documents', N'Test arrange row mirroring the Documents manifest.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Normal', N'Available', N'1.0.0', 10, 1, N'Builtin');");
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2627 or 2601)
        {
            // A parallel test inserted the same row; the wanted state exists.
        }
    }

    /// <summary>Builds a real caller guard for a caller holding <paramref name="codes"/> (used by the connector service tests).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller's user id.</param>
    /// <param name="codes">The permission codes the caller holds.</param>
    /// <returns>The guard.</returns>
    public static CatalogCallerGuard GuardFor(Guid tenantId, Guid userId, IEnumerable<string> codes) =>
        new(new FixedTenant(tenantId), new FixedCaller(userId), new FixedPermissions(codes), NullLogger<CatalogCallerGuard>.Instance);

    /// <summary>Builds the real tenant tool-call settings service over the test database.</summary>
    /// <param name="limits">The catalog limits that carry the platform defaults.</param>
    /// <returns>The service.</returns>
    public static TenantAgentSettingsService SettingsService(AgentCatalogLimits? limits = null) =>
        new(new SqlTenantAgentSettingsStore(ConnectionString), limits ?? new AgentCatalogLimits(), NullLogger<TenantAgentSettingsService>.Instance);

    /// <summary>Publishes an agent version the way the Console does: with the row version the reviewer just read.</summary>
    /// <param name="actor">The publisher.</param>
    /// <param name="agentVersionId">The agent version to publish.</param>
    /// <param name="expectedRowVersion">An explicit token to send; null reads the current one (or sends <see cref="UnknownRowVersion"/> when the actor cannot see the version).</param>
    public static async Task PublishAgentAsync(Actor actor, Guid agentVersionId, string? expectedRowVersion = null)
    {
        expectedRowVersion ??= (await actor.AgentReader.GetVersionAsync(actor.TenantId, agentVersionId, default))?.RowVersion ?? UnknownRowVersion;
        await actor.Agents.PublishVersionAsync(agentVersionId, expectedRowVersion, default);
    }

    /// <summary>Publishes a tool version with the row version the reviewer just read.</summary>
    /// <param name="actor">The publisher.</param>
    /// <param name="toolVersionId">The tool version to publish.</param>
    /// <param name="expectedRowVersion">An explicit token to send; null reads the current one (or sends <see cref="UnknownRowVersion"/> when the actor cannot see the version).</param>
    public static async Task PublishToolAsync(Actor actor, Guid toolVersionId, string? expectedRowVersion = null)
    {
        expectedRowVersion ??= (await actor.ToolReader.GetVersionsAsync(actor.TenantId, new[] { toolVersionId }, default)).FirstOrDefault()?.RowVersion ?? UnknownRowVersion;
        await actor.Tools.PublishVersionAsync(toolVersionId, expectedRowVersion, default);
    }

    /// <summary>Creates a tool, saves a draft as <paramref name="actor"/> and publishes it, returning the published tool version id.</summary>
    /// <param name="actor">The tool's author.</param>
    /// <param name="name">The tool name.</param>
    /// <param name="draft">The draft content, or a read-only tool when null.</param>
    /// <param name="publisher">Who publishes; when null a fresh Approver (a different person from the author) does.</param>
    public static async Task<Guid> PublishedToolVersionAsync(Actor actor, string name, ToolDraft? draft = null, Actor? publisher = null)
    {
        draft ??= ToolDraft();
        var toolId = await actor.Tools.CreateToolAsync(new CreateToolRequest(null, name, "A test tool."), default);
        var versionId = await actor.Tools.SaveDraftVersionAsync(toolId, draft, default);
        publisher ??= ActAs(actor.TenantId, await CreateUserAsync(), ApproverCodes);
        await PublishToolAsync(publisher, versionId);
        return versionId;
    }

    /// <summary>A tool name unique to the test run.</summary>
    public static string UniqueToolName() => "tool_" + Guid.NewGuid().ToString("N")[..12];
}
