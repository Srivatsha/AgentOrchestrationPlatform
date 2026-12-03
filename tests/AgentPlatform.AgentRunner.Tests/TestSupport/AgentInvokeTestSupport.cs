// File: AgentInvokeTestSupport.cs
// Shared setup for the agent.invoke tests. Everything that carries behaviour is real: the SQL Server
// database, the Agent Catalog's real writers and readers (two users, maker-checker), the real
// composition root (AddAgentRunnerInfrastructureCore) with its real Harness, LLM Gateway, scripted fake
// provider and Toolkit. The ONLY doubles are the recording connector registry, session provider and
// connector used by the safety tests to prove that a refused tool call never reaches them; the golden
// path test uses none of them.
//
// Ambient seams the Gateway host normally supplies for the catalog (caller, tenant, permission set) are
// small fixed implementations, exactly as the Agent Catalog's own integration tests do.
//
// Queue step 16: a world is no longer a private tenant. CreateWorldAsync returns the fixed Test Main tenant with the fixed Maker (author) and Checker (approver) users, and
// CreateForeignWorldAsync returns Acme Corp for the "foreign tenant" checks. Every name a test makes (tools, agents, connector definitions, connections, workflows, assets, scopes)
// is unique per run with the "tst-" prefix (FixedTestData.UniqueName), because the published versions are immutable and stay behind; scripts/dev-cleanup-test-data.ps1 removes them
// after an hour. Rows a test inserts itself are removed through SqlTestSupport.RowSet.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>Helpers for building catalog data, a composed host, and recording doubles for agent.invoke tests.</summary>
public static class AgentInvokeTestSupport
{
    /// <summary>The permission codes a maker (author) holds.</summary>
    public static readonly string[] AuthorCodes = { "agents.view", "agents.manage", "tools.manage" };

    /// <summary>The permission codes a checker (publisher) holds.</summary>
    public static readonly string[] ApproverCodes = { "agents.view", "agents.publish", "tools.publish" };

    /// <summary>A tenant, its author and approver users, and ready-made catalog actors for each.</summary>
    /// <param name="TenantId">The tenant.</param>
    /// <param name="Author">The maker's actor.</param>
    /// <param name="Approver">The checker's actor (a different user).</param>
    public sealed record World(Guid TenantId, Actor Author, Actor Approver) : IAsyncDisposable
    {
        /// <summary>True for a world made by <see cref="CreateIsolatedWorldAsync"/>, which owns the Test Isolation lock and releases it when disposed.</summary>
        public bool OwnsRows { get; init; }

        /// <summary>Releases the lock of a world that owns one (removing the rows it registered first); does nothing for a world in a shared tenant.</summary>
        /// <returns>A task that completes when the lock is released.</returns>
        /// <remarks>Steps: 1. Return at once unless this world owns its row set. 2. Dispose the row set (purges its rows, resets the tenant, releases the lock).</remarks>
        public async ValueTask DisposeAsync()
        {
            if (OwnsRows && Rows is not null)
            {
                await Rows.DisposeAsync();
            }
        }

        /// <summary>A short unique suffix of this world (8 lowercase hex characters), so credential scope names do not collide inside the shared Test Main tenant.</summary>
        public string Suffix { get; init; } = Guid.NewGuid().ToString("N")[..8];

        /// <summary>Makes a credential scope name unique to this world (scopes of different tests in one tenant would otherwise share approved destinations in the Broker's policy).</summary>
        /// <param name="logical">The readable scope name, for example "invoke".</param>
        /// <returns>"logical-suffix" (letters, digits and dashes only).</returns>
        public string Scope(string logical) => logical + "-" + Suffix;

        /// <summary>The catalog name CreateToolAsync gives a tool of this world (tools are unique per tenant by name, and the shared tenants keep their published tools), which is also the name the model sees.</summary>
        /// <param name="logical">The readable name a test uses for the tool, for example "lookup_items".</param>
        /// <returns>"tst-" plus the name (underscores become dashes) and this world's suffix, so it is the same on every call for this world and different for every other world.</returns>
        public string ToolName(string logical) =>
            logical.StartsWith(FixedTestData.NamePrefix, StringComparison.Ordinal) ? logical : FixedTestData.NamePrefix + Regex.Replace(logical, "[^A-Za-z0-9-]", "-") + "-" + Suffix;

        /// <summary>The row set that removes the rows this world's tests insert (projects, workflows, runs, assets): the lock-holding set of a serialized tenant, else the process-wide set.</summary>
        public SqlTestSupport.RowSet? Rows { get; init; }

        /// <summary>The row set to register inserted rows in.</summary>
        public SqlTestSupport.RowSet Held => Rows ?? SqlTestSupport.RowSet.Ambient;
    }

    /// <summary>The catalog services as one user sees them.</summary>
    /// <param name="TenantId">The tenant.</param>
    /// <param name="UserId">The acting user.</param>
    /// <param name="Agents">Agent writer.</param>
    /// <param name="Tools">Tool writer.</param>
    /// <param name="AgentReader">Agent reader.</param>
    /// <param name="ToolReader">Tool reader.</param>
    public sealed record Actor(Guid TenantId, Guid UserId, IAgentCatalogWriter Agents, IToolCatalogWriter Tools, IAgentCatalogReader AgentReader, IToolCatalogReader ToolReader);

    /// <summary>A caller accessor fixed to one user.</summary>
    private sealed class FixedCaller : ICallerContextAccessor
    {
        /// <summary>Creates the accessor.</summary>
        /// <param name="userId">The user every call acts as.</param>
        public FixedCaller(Guid userId) => CurrentUserId = userId;

        /// <summary>The fixed user.</summary>
        public Guid CurrentUserId { get; }
    }

    /// <summary>A tenant accessor fixed to one tenant.</summary>
    private sealed class FixedTenant : ITenantContextAccessor
    {
        /// <summary>Creates the accessor.</summary>
        /// <param name="tenantId">The tenant every call acts in.</param>
        public FixedTenant(Guid tenantId) => Current = new TenantId(tenantId);

        /// <summary>The fixed tenant.</summary>
        public TenantId Current { get; }
    }

    /// <summary>A permission checker that grants a fixed set of permission codes.</summary>
    private sealed class FixedPermissions : IPermissionChecker
    {
        private readonly HashSet<string> _codes;

        /// <summary>Creates the checker.</summary>
        /// <param name="codes">The granted permission codes.</param>
        public FixedPermissions(IEnumerable<string> codes) => _codes = new HashSet<string>(codes);

        /// <summary>Whether the code is in the granted set (tenant and user are ignored).</summary>
        /// <param name="tenantId">The tenant (unused).</param>
        /// <param name="userId">The user (unused).</param>
        /// <param name="permissionCode">The code to check.</param>
        /// <returns>True when granted.</returns>
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(_codes.Contains(permissionCode));
    }

    /// <summary>A project validator that accepts every project id.</summary>
    private sealed class AnyProject : IProjectValidator
    {
        /// <summary>Always reports the project as existing.</summary>
        /// <param name="projectId">The project id (unused).</param>
        /// <returns>True.</returns>
        public Task<bool> ProjectExistsAsync(Guid projectId) => Task.FromResult(true);
    }

    /// <summary>Returns the fixed Test Main world: its Maker as the author and its Checker as the approver (nothing is inserted).</summary>
    /// <returns>The world.</returns>
    /// <remarks>
    /// Steps: 1. Make sure the fixed test data exists (idempotent, once per process). 2. Arrange the HttpApi row and its 'request' operation for the catalog readers.
    /// 3. Build the actors for the fixed Maker (author codes) and fixed Checker (approver codes), who are different users, so maker-checker still holds.
    /// </remarks>
    public static async Task<World> CreateWorldAsync()
    {
        await FixedTestData.EnsureAsync();
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(SqlTestSupport.ConnectionString);
        return new World(FixedTestData.TestMain, ActAs(FixedTestData.TestMain, FixedTestData.Users.MainMaker, AuthorCodes), ActAs(FixedTestData.TestMain, FixedTestData.Users.MainChecker, ApproverCodes));
    }

    /// <summary>
    /// Returns a second tenant for "foreign tenant" checks. By default it is Acme Corp (its Admin authors, a Test Main Checker publishes: the catalog needs only an existing user and
    /// maker-checker needs a different one), which nothing cleans up, so it must receive no published version. A test that has to publish catalog rows there passes
    /// <paramref name="publishes"/> to get Test Settings instead (its Author and Approver), where the tst- named published rows are removed by scripts/dev-cleanup-test-data.ps1.
    /// </summary>
    /// <param name="publishes">True when the test publishes tools or agents in the foreign tenant.</param>
    /// <returns>The world of the foreign tenant.</returns>
    /// <remarks>
    /// Steps: 1. Make sure the fixed data exists. 2. Arrange the HttpApi operation. 3. Build the actors of Acme Corp, or of Test Settings when the test publishes.
    /// A test that also seeds projects or runs in Test Settings, or changes its settings, holds <c>SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings)</c> around it.
    /// </remarks>
    public static async Task<World> CreateForeignWorldAsync(bool publishes = false)
    {
        await FixedTestData.EnsureAsync();
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(SqlTestSupport.ConnectionString);
        if (publishes)
        {
            return new World(FixedTestData.TestSettings, ActAs(FixedTestData.TestSettings, FixedTestData.Users.SettingsAuthor, AuthorCodes), ActAs(FixedTestData.TestSettings, FixedTestData.Users.SettingsApprover, ApproverCodes));
        }

        return new World(FixedTestData.AcmeCorp, ActAs(FixedTestData.AcmeCorp, FixedTestData.Users.AcmeAdmin, AuthorCodes), ActAs(FixedTestData.AcmeCorp, FixedTestData.Users.MainChecker, ApproverCodes));
    }

    /// <summary>
    /// Returns the world of the serialized tenant a test has locked: Test Settings (its Author and Approver) or Test Isolation (its Author and Admin). Use it for tests that need a tenant to
    /// themselves (a tenant-wide fact such as "no Documents tool exists", tenant provider keys, tenant agent settings).
    /// </summary>
    /// <param name="held">The lock-holding row set from <c>SqlTestSupport.RowSet.LockAsync</c>; the rows the world seeds are removed through it before the lock is released.</param>
    /// <returns>The world of the locked tenant.</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists and arrange the HttpApi operation. 2. Pick the tenant from the lock. 3. Build the actors of that tenant's fixed Author and a different fixed user who publishes.</remarks>
    public static async Task<World> CreateLockedWorldAsync(SqlTestSupport.RowSet held)
    {
        await FixedTestData.EnsureAsync();
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(SqlTestSupport.ConnectionString);
        var tenant = held.LockedTenant ?? throw new ArgumentException("The row set holds no tenant lock.", nameof(held));
        var (author, approver) = tenant == FixedTestData.TestSettings
            ? (FixedTestData.Users.SettingsAuthor, FixedTestData.Users.SettingsApprover)
            : (FixedTestData.Users.IsolationAuthor, FixedTestData.Users.IsolationAdmin);
        return new World(tenant, ActAs(tenant, author, AuthorCodes), ActAs(tenant, approver, ApproverCodes)) { Rows = held };
    }

    /// <summary>
    /// Takes the Test Isolation lock and returns its world, which releases the lock when disposed (<c>await using var world = await CreateIsolatedWorldAsync();</c>). For tests that claim the
    /// next pending connection test of the tenant, count tenant rows, or need credential scopes no other connection of the tenant approves.
    /// </summary>
    /// <returns>The world of Test Isolation, owning the lock.</returns>
    /// <remarks>Steps: 1. Take the lock. 2. Build the locked world and mark it as the owner of the lock. 3. On failure release the lock.</remarks>
    public static async Task<World> CreateIsolatedWorldAsync()
    {
        var held = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        try
        {
            return (await CreateLockedWorldAsync(held)) with { OwnsRows = true };
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
    }

    /// <summary>Registers a Mailbox, Relational or Browser credential scope for the world's tenant (what adding a login does), so the connection wizard and promotion accept it; the world's row set removes it.</summary>
    /// <param name="world">The world.</param>
    /// <param name="targetType">Mailbox, Relational or Browser (an HttpApi scope goes on the platform list instead).</param>
    /// <param name="scopeName">The scope name (letters, digits and dashes, at most 40 characters).</param>
    /// <returns>A task that completes when the scope is registered.</returns>
    /// <remarks>Steps: 1. Insert the row unless it exists. 2. Remember it in the world's row set.</remarks>
    public static async Task RegisterTenantScopeAsync(World world, string targetType, string scopeName)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "IF NOT EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = @Ty AND ScopeName = @S) INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, @Ty, @S, @U);";
        command.Parameters.AddWithValue("@T", world.TenantId);
        command.Parameters.AddWithValue("@Ty", targetType);
        command.Parameters.AddWithValue("@S", scopeName);
        command.Parameters.AddWithValue("@U", world.Author.UserId);
        await command.ExecuteNonQueryAsync();
        world.Held.AddTenantScope(world.TenantId, targetType, scopeName);
    }

    /// <summary>Removes the tenant-wide and project provider keys of a locked tenant (a key a test set must not outlive it).</summary>
    /// <param name="tenantId">Test Settings or Test Isolation.</param>
    /// <returns>A task that completes when the rows are deleted.</returns>
    /// <remarks>Steps: 1. Delete the tenant's project keys, then its tenant keys, in one statement batch.</remarks>
    public static async Task ClearProviderKeysAsync(Guid tenantId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM llm.ProjectProviderKeys WHERE TenantId = @T; DELETE FROM llm.TenantProviderKeys WHERE TenantId = @T;";
        command.Parameters.AddWithValue("@T", tenantId);
        await command.ExecuteNonQueryAsync();
    }

    private static readonly ConcurrentDictionary<Guid, string> ToolNamesById = new();

    /// <summary>The catalog name a tool was really given (the logical name plus a unique suffix), which is the name the model sees and a scripted call must use.</summary>
    /// <param name="toolId">The tool id returned by CreateToolAsync.</param>
    /// <returns>The unique tool name.</returns>
    public static string NameOf(Guid toolId) => ToolNamesById[toolId];

    /// <summary>Archives a tool as an administrator would (tools.archive is held only by Admin, so the Author actor cannot).</summary>
    /// <param name="world">The world whose tenant owns the tool.</param>
    /// <param name="toolId">The tool to archive.</param>
    public static Task ArchiveToolAsync(World world, Guid toolId) =>
        ActAs(world.TenantId, world.Author.UserId, AuthorCodes.Append("tools.archive")).Tools.ArchiveToolAsync(toolId, default);

    /// <summary>Builds the real tenant tool-call settings service over the test database.</summary>
    /// <param name="limits">The catalog limits that carry the platform defaults.</param>
    /// <returns>The service.</returns>
    public static TenantAgentSettingsService SettingsService(AgentCatalogLimits? limits = null) =>
        new(new SqlTenantAgentSettingsStore(SqlTestSupport.ConnectionString), limits ?? new AgentCatalogLimits(), NullLogger<TenantAgentSettingsService>.Instance);

    /// <summary>Builds the real catalog services for one user.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="codes">The permission codes the user holds.</param>
    /// <returns>The actor.</returns>
    /// <param name="engines">A stand-in for the registered engines used when a tool pins a definition version; null reads them from the connector catalog.</param>
    public static Actor ActAs(Guid tenantId, Guid userId, IEnumerable<string> codes, AgentPlatform.AgentCatalog.Application.Connectors.IRegisteredEngineSource? engines = null)
    {
        var limits = new AgentCatalogLimits { ModelAliases = new[] { "standard", "reasoning", "no-such-alias" } };
        var agentStore = new SqlAgentCatalogStore(SqlTestSupport.ConnectionString);
        var toolStore = new SqlToolCatalogStore(SqlTestSupport.ConnectionString, engines);
        var validation = new CatalogValidation(limits);
        var guard = new CatalogCallerGuard(new FixedTenant(tenantId), new FixedCaller(userId), new FixedPermissions(codes), NullLogger<CatalogCallerGuard>.Instance);
        return new Actor(
            tenantId, userId,
            // build-capabilities-17b: the writer judges declared capabilities with the real services (the rest of the Runner tests declare none, so nothing changes for them).
            new AgentCatalogWriter(agentStore, new AnyProject(), guard, validation, limits, SettingsService(limits), NullLogger<AgentCatalogWriter>.Instance,
                new CapabilityDeclarationService(
                    new SqlCapabilityCatalogReader(SqlTestSupport.ConnectionString), new SqlCapabilityConnectionReader(SqlTestSupport.ConnectionString),
                    new SqlConnectorAvailabilityReader(SqlTestSupport.ConnectionString), new SqlSecureTextAssetCheck(SqlTestSupport.ConnectionString)),
                // build-agents-as-tools (17.1b-1): the writer judges delegate pins and kinds with the real services, so a test agent can pin another published agent version.
                approvals: null,
                delegation: new AgentPlatform.AgentCatalog.Application.Services.DelegationValidator(
                    new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlDelegationGraphReader(SqlTestSupport.ConnectionString), new SqlCapabilityCatalogReader(SqlTestSupport.ConnectionString),
                    SettingsService(limits), NullLogger<AgentPlatform.AgentCatalog.Application.Services.DelegationValidator>.Instance),
                kinds: new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlAgentKindReader(SqlTestSupport.ConnectionString)),
            new ToolCatalogWriter(toolStore, new AnyProject(), guard, validation, NullLogger<ToolCatalogWriter>.Instance),
            new AgentCatalogReader(agentStore),
            new ToolCatalogReader(toolStore));
    }

    /// <summary>
    /// Creates and publishes a tool: the author saves a draft, the approver publishes it.
    /// </summary>
    /// <param name="world">The world.</param>
    /// <param name="name">The tool name the model sees.</param>
    /// <param name="operationConfigJson">The pinned operation config (method, url, argumentMapping).</param>
    /// <param name="inputSchemaJson">The pinned input schema.</param>
    /// <param name="scope">The credential scope name, or null for none. "invoke" is on the platform's allowed scope list (registry.AllowedCredentialScopes), which promotion checks; a unique scope would be refused there.</param>
    /// <param name="publish">False to leave the version a Draft.</param>
    /// <returns>The tool id and tool version id.</returns>
    public static async Task<(Guid ToolId, Guid ToolVersionId)> CreateToolAsync(
        World world, string name, string operationConfigJson, string inputSchemaJson, string? scope = "invoke", bool publish = true)
    {
        var uniqueName = world.ToolName(name);
        var toolId = await world.Author.Tools.CreateToolAsync(new CreateToolRequest(null, uniqueName, "A test tool for " + name), default);
        ToolNamesById[toolId] = uniqueName;
        var versionId = await world.Author.Tools.SaveDraftVersionAsync(
            toolId,
            new ToolDraft("HttpApi", operationConfigJson, inputSchemaJson, ToolSideEffect.ReadOnly, scope is null ? null : "HttpApi", scope),
            default);
        if (publish)
        {
            var rowVersion = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single().RowVersion;
            await world.Approver.Tools.PublishToolVersionAsync(versionId, rowVersion);
        }

        return (toolId, versionId);
    }

    /// <summary>
    /// Creates a tool on any connector type and operation key (the author saves a draft with no credential scope), optionally publishing it as the approver.
    /// Used with a <see cref="ThrowawayConnector"/>, whose operations are real catalog rows with no shipped runtime.
    /// </summary>
    /// <param name="world">The world.</param>
    /// <param name="connectorType">The connector type.</param>
    /// <param name="operationKey">The operation key the tool names.</param>
    /// <param name="name">The tool name the model sees.</param>
    /// <param name="publish">False to leave the version a Draft.</param>
    /// <returns>The tool id and tool version id.</returns>
    public static async Task<(Guid ToolId, Guid ToolVersionId)> CreateConnectorToolAsync(World world, string connectorType, string operationKey, string name, bool publish = true)
    {
        var uniqueName = world.ToolName(name);
        var toolId = await world.Author.Tools.CreateToolAsync(new CreateToolRequest(null, uniqueName, "A test tool for " + name), default);
        ToolNamesById[toolId] = uniqueName;
        var versionId = await world.Author.Tools.SaveDraftVersionAsync(
            toolId,
            new ToolDraft(connectorType, "{\"url\":\"https://example.test/api\"}", "{\"type\":\"object\",\"properties\":{}}", ToolSideEffect.ReadOnly, null, null) { ConnectorOperationKey = operationKey },
            default);
        if (publish)
        {
            var rowVersion = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { versionId }, default)).Single().RowVersion;
            await world.Approver.Tools.PublishToolVersionAsync(versionId, rowVersion);
        }

        return (toolId, versionId);
    }

    /// <summary>Publishes a tool version as the approver, using the row version the reviewer would have seen.</summary>
    /// <param name="writer">The tool writer.</param>
    /// <param name="toolVersionId">The version to publish.</param>
    /// <param name="rowVersion">The expected row version.</param>
    /// <returns>A task that completes when published.</returns>
    public static Task PublishToolVersionAsync(this IToolCatalogWriter writer, Guid toolVersionId, string rowVersion) =>
        writer.PublishVersionAsync(toolVersionId, rowVersion, default);

    /// <summary>Creates an agent with a saved draft version pinning the given tool versions, optionally publishing it.</summary>
    /// <param name="world">The world.</param>
    /// <param name="instructions">The system instructions.</param>
    /// <param name="modelAlias">The logical model alias, or null.</param>
    /// <param name="maxIterations">The iteration ceiling.</param>
    /// <param name="maxContextTokens">The context token limit.</param>
    /// <param name="toolVersionIds">The pinned tool versions.</param>
    /// <param name="publish">False to leave it a Draft.</param>
    /// <returns>The agent id and agent version id.</returns>
    /// <param name="caps">The version's tool-call caps, or null for the defaults (the tenant maximum must allow them).</param>
    /// <param name="inputSchemaJson">The version's input schema (agent contracts), or null for a schema-less input.</param>
    /// <param name="outputSchemaJson">The version's output schema (agent contracts), or null for a free-text output.</param>
    public static async Task<(Guid AgentId, Guid AgentVersionId)> CreateAgentAsync(
        World world, string instructions, string? modelAlias, int maxIterations, int maxContextTokens, IReadOnlyList<Guid> toolVersionIds, bool publish = true,
        AgentToolCallLimits? caps = null, string? inputSchemaJson = null, string? outputSchemaJson = null)
    {
        var agentId = await world.Author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), "test agent"), default);
        var versionId = await world.Author.Agents.SaveDraftVersionAsync(
            agentId,
            new AgentDraft(instructions, modelAlias, maxIterations, maxContextTokens, toolVersionIds, caps?.MaxToolCallsPerResponse, caps?.MaxToolCallsPerNode, inputSchemaJson, outputSchemaJson),
            default);
        if (publish)
        {
            await PublishAgentVersionAsync(world, versionId);
        }

        return (agentId, versionId);
    }

    /// <summary>Sets the tenant's tool-call maximum through the real settings service (the author's user id is recorded as the actor).</summary>
    /// <param name="world">The world.</param>
    /// <param name="perResponse">The new per-response maximum.</param>
    /// <param name="perNode">The new per-node maximum.</param>
    /// <returns>A task that completes when stored.</returns>
    public static Task SetTenantMaximumAsync(World world, int perResponse, int perNode) =>
        SettingsService().SetAsync(world.TenantId, perResponse, perNode, world.Author.UserId, default);

    /// <summary>Publishes an agent version as the approver.</summary>
    /// <param name="world">The world.</param>
    /// <param name="agentVersionId">The version to publish.</param>
    /// <returns>A task that completes when published.</returns>
    public static async Task PublishAgentVersionAsync(World world, Guid agentVersionId)
    {
        var rowVersion = (await world.Approver.AgentReader.GetVersionAsync(world.TenantId, agentVersionId, default))!.RowVersion;
        await world.Approver.Agents.PublishVersionAsync(agentVersionId, rowVersion, default);
    }

    /// <summary>Saves a new draft version of an existing agent (with new content) and publishes it: "version N+1".</summary>
    /// <param name="world">The world.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="instructions">The new instructions.</param>
    /// <param name="toolVersionIds">The new pinned tools.</param>
    /// <returns>The new published version id.</returns>
    /// <param name="caps">The new version's tool-call caps, or null for the defaults.</param>
    public static async Task<Guid> PublishNextVersionAsync(World world, Guid agentId, string instructions, IReadOnlyList<Guid> toolVersionIds, AgentToolCallLimits? caps = null, string? inputSchemaJson = null, string? outputSchemaJson = null)
    {
        var versionId = await world.Author.Agents.SaveDraftVersionAsync(
            agentId,
            new AgentDraft(instructions, null, 5, 8000, toolVersionIds, caps?.MaxToolCallsPerResponse, caps?.MaxToolCallsPerNode, inputSchemaJson, outputSchemaJson),
            default);
        await PublishAgentVersionAsync(world, versionId);
        return versionId;
    }

    /// <summary>The input schema used by most tests: a required string "q" and an optional integer "limit".</summary>
    public const string QuerySchema = "{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"},\"limit\":{\"type\":\"integer\"}},\"required\":[\"q\"]}";

    /// <summary>Builds a configuration that routes the default chain and two model aliases to the scripted fake provider.</summary>
    /// <param name="brokerBaseAddress">The Credential Broker address (unused by recording-double tests).</param>
    /// <param name="allowedHost">Retired (build-destination-simplification: there is no outbound host list); kept so existing callers compile, and not used.</param>
    /// <param name="allowScriptedToolCalls">Whether the fake provider honours FAKE_TOOL_CALL: directives (tests need true).</param>
    /// <returns>The configuration.</returns>
    public static IConfiguration BuildConfiguration(string brokerBaseAddress, string allowedHost = "api.github.com", bool allowScriptedToolCalls = true)
    {
        var baseConfiguration = AgentRunnerTestHostFactory.BuildConfiguration(
            taskHubName: $"agentinvoke-{Guid.NewGuid():N}",
            credentialBrokerBaseAddress: brokerBaseAddress,
            platformApiBaseAddress: "http://localhost:1");
        return new ConfigurationBuilder()
            .AddConfiguration(baseConfiguration)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LlmGateway:FakeProvider:AllowScriptedToolCalls"] = allowScriptedToolCalls ? "true" : "false",
                ["LlmRouting:ModelAliases:reasoning:0:ProviderId"] = "fake-provider",
                ["LlmRouting:ModelAliases:reasoning:0:ModelId"] = "fake-reasoning-v1",
                ["LlmRouting:DefaultChainsByComplexityHint:default:0:ModelId"] = "fake-default-v1"
            })
            .Build();
    }

    /// <summary>Builds the real composed provider, optionally replacing registrations (used only to slot in recording doubles).</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="replace">An optional hook to override registrations after the real composition.</param>
    /// <returns>The provider.</returns>
    public static ServiceProvider BuildProvider(IConfiguration configuration, Action<IServiceCollection>? replace = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug());
        services.AddAgentRunnerInfrastructureCore(configuration);
        replace?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>Builds a node context for an agent.invoke node.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="agentId">The pinned agent id.</param>
    /// <param name="agentVersionId">The pinned agent version id.</param>
    /// <param name="taskInput">The task text.</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <returns>The context.</returns>
    public static NodeContext Context(Guid runId, Guid tenantId, Guid agentId, Guid agentVersionId, string taskInput, string nodeId = "agent1") =>
        new(runId, tenantId, nodeId, "agent.invoke",
            new Dictionary<string, string> { ["AgentId"] = agentId.ToString(), ["AgentVersionId"] = agentVersionId.ToString(), ["TaskInput"] = taskInput },
            NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

    /// <summary>Seeds an execution.RunHistory row for a run (cost ledger rows reference it).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <returns>A new run id.</returns>
    public static async Task<Guid> SeedRunAsync(Guid tenantId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var graph = SqlTestSupport.BuildGraphDocumentJson("a", new[] { new SqlTestSupport.GraphNodeSeed("a", "terminal", new Dictionary<string, string>()) }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());
        var versionId = await SqlTestSupport.SeedWorkflowVersionAsync(connection, tenantId, FixedTestData.UniqueName("ai"), graph);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, versionId);
        return runId;
    }

    /// <summary>Counts, for a run and node, the observability.CostLedger rows attributed to the node via NodeKey.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <returns>The row count, prompt-token sum and the distinct models.</returns>
    public static async Task<(int Rows, int PromptTokens, string[] Models)> LedgerForNodeAsync(Guid runId, string nodeId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Model, PromptTokens FROM observability.CostLedger WHERE RunId = @R AND NodeKey = @K;";
        command.Parameters.AddWithValue("@R", runId);
        command.Parameters.AddWithValue("@K", AgentPlatform.LlmGateway.Domain.NodeKey.FromNodeId(nodeId));
        var models = new List<string>();
        var tokens = 0;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            models.Add(reader.GetString(0));
            tokens += reader.GetInt32(1);
        }

        return (models.Count, tokens, models.Distinct().ToArray());
    }

    /// <summary>A runtime session handle that is always open; carries no connection payload.</summary>
    private sealed class OpenHandle : IRuntimeSessionHandle
    {
        /// <summary>Creates an always-open handle for a run and target type.</summary>
        /// <param name="runId">The run the session belongs to.</param>
        /// <param name="targetType">The credential target type.</param>
        public OpenHandle(RunId runId, string targetType)
        {
            RunId = runId;
            TargetType = targetType;
        }

        public SessionId Id { get; } = SessionId.NewSessionId();

        public RunId RunId { get; }

        public string TargetType { get; }

        public DateTimeOffset CredentialExpiresAt { get; } = DateTimeOffset.UtcNow.AddMinutes(5);

        public bool IsOpen => true;

        /// <summary>Runs nothing; this handle carries no command channel.</summary>
        /// <param name="command">The command (unused).</param>
        /// <param name="ct">Cancellation token (unused).</param>
        /// <returns>An empty string.</returns>
        public Task<string> ExecuteCommandAsync(string command, CancellationToken ct) => Task.FromResult(string.Empty);
    }

    /// <summary>A session provider that records every request and never talks to a Credential Broker.</summary>
    public sealed class RecordingSessionProvider : ISessionProvider
    {
        private readonly ConcurrentQueue<SessionRequest> _opens = new();

        /// <summary>Every session request received.</summary>
        public IReadOnlyList<SessionRequest> Opens => _opens.ToArray();

        /// <summary>The number of sessions closed.</summary>
        public int CloseCount { get; private set; }

        /// <inheritdoc/>
        public string TargetType => "HttpApi";

        /// <inheritdoc/>
        public Task<IRuntimeSessionHandle> OpenAsync(SessionRequest request, CancellationToken ct)
        {
            _opens.Enqueue(request);
            return Task.FromResult<IRuntimeSessionHandle>(new OpenHandle(request.RunId, request.TargetType));
        }

        /// <inheritdoc/>
        public Task CloseAsync(IRuntimeSessionHandle handle)
        {
            CloseCount++;
            return Task.CompletedTask;
        }
    }

    /// <summary>A connector that records the invocations it receives and answers 200.</summary>
    public sealed class RecordingConnector : IToolConnector
    {
        private readonly ConcurrentQueue<ToolInvocationRequest> _invocations = new();

        /// <summary>Every invocation received.</summary>
        public IReadOnlyList<ToolInvocationRequest> Invocations => _invocations.ToArray();

        /// <inheritdoc/>
        public string ConnectorType => "HttpApi";

        /// <inheritdoc/>
        public Task ConnectAsync(AgentPlatform.AgentToolkit.Application.Interfaces.ISessionHandle session, CancellationToken ct) => Task.CompletedTask;

        /// <inheritdoc/>
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            _invocations.Enqueue(request);
            return Task.FromResult(ToolInvocationResult.Ok("{\"statusCode\":200,\"body\":\"recorded\"}", false));
        }

        /// <summary>When true, DisconnectAsync throws (proves the session is still closed).</summary>
        public bool ThrowOnDisconnect { get; set; }

        /// <inheritdoc/>
        public Task DisconnectAsync() => ThrowOnDisconnect ? throw new InvalidOperationException("disconnect failed") : Task.CompletedTask;
    }

    /// <summary>A connector registry that records every connector type asked for.</summary>
    public sealed class RecordingConnectorRegistry : IConnectorRegistry
    {
        private readonly ConcurrentQueue<string> _created = new();

        /// <summary>The connector the registry hands out.</summary>
        public RecordingConnector Connector { get; } = new();

        /// <summary>Every connector type requested via CreateConnector.</summary>
        public IReadOnlyList<string> Created => _created.ToArray();

        /// <inheritdoc/>
        public IToolConnector CreateConnector(string connectorType)
        {
            _created.Enqueue(connectorType);
            return Connector;
        }

        /// <inheritdoc/>
        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => new[] { "HttpApi" };
    }
}
