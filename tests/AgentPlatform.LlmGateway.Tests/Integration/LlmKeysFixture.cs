// File: LlmKeysFixture.cs
// Seeds, once per test class, the real rows the provider-key, routing and usage integration tests share:
// two tenants (so cross-tenant isolation can be proven), two projects in the first tenant and one in the
// second, plus a workflow version and run per tenant for ledger rows. Every id is freshly generated, so
// repeated runs never interfere. It also builds the REAL service graph (SQL key store with a freshly
// generated in-memory key-encryption key, resolver, cache, admin services) over the test database named by
// AGENTPLATFORM_TEST_DATABASE. No key-encryption key is ever read from configuration here.

using System.Security.Cryptography;

using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;
using AgentPlatform.LlmGateway.Infrastructure.Security;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

/// <summary>An IDbContextFactory over the test database for the llm schema.</summary>
public sealed class TestLlmSettingsFactory : IDbContextFactory<LlmSettingsDbContext>
{
    private readonly DbContextOptions<LlmSettingsDbContext> _options =
        new DbContextOptionsBuilder<LlmSettingsDbContext>().UseSqlServer(LlmKeysFixture.ConnectionString).Options;

    /// <summary>Creates a new context.</summary>
    /// <returns>A context the caller disposes.</returns>
    public LlmSettingsDbContext CreateDbContext() => new(_options);
}

/// <summary>The real service graph the integration tests exercise, built over the test database.</summary>
public sealed class LlmKeysGraph
{
    /// <summary>The factory for llm contexts.</summary>
    public required TestLlmSettingsFactory Factory { get; init; }

    /// <summary>The key-encryption cipher (null when built without one).</summary>
    public AesGcmProviderKeyCipher? Cipher { get; init; }

    /// <summary>The SQL key store (admin write side and plaintext reader).</summary>
    public required SqlProviderKeyStore Store { get; init; }

    /// <summary>The resolved-key cache.</summary>
    public required ProviderKeyCache Cache { get; init; }

    /// <summary>The tenant settings store.</summary>
    public required SqlTenantLlmSettingsStore Settings { get; init; }

    /// <summary>The settings service.</summary>
    public required TenantLlmSettingsService SettingsService { get; init; }

    /// <summary>The key resolver used by the call path.</summary>
    public required ProviderKeyResolver Resolver { get; init; }

    /// <summary>The admin service used by the HTTP layer.</summary>
    public required ProviderKeyAdminService Admin { get; init; }

    /// <summary>The routing admin service.</summary>
    public required RoutingAdminService RoutingAdmin { get; init; }

    /// <summary>The database routing provider (also the routing cache).</summary>
    public required DatabaseTenantRoutingTableProvider Routing { get; init; }
}

/// <summary>Seeds tenants, projects and runs and builds the real service graph.</summary>
public sealed class LlmKeysFixture : IAsyncLifetime
{
    /// <summary>Connection string of the test database.</summary>
    public static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>The seeded dev user, used as the acting user and run starter.</summary>
    public static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A plaintext fake key that must never appear in any response, log or database column.</summary>
    public const string FakeKeyA1 = "sk-test-project-a1-0123456789ABCDEF";

    /// <summary>A second fake key.</summary>
    public const string FakeKeyA2 = "sk-test-project-a2-0123456789ABCDEF";

    /// <summary>A third fake key (tenant default).</summary>
    public const string FakeTenantKey = "sk-test-tenant-default-0123456789";

    /// <summary>A key belonging to the other tenant.</summary>
    public const string FakeKeyB = "sk-test-other-tenant-0123456789AB";

    /// <summary>First tenant.</summary>
    public Guid TenantA { get; private set; }

    /// <summary>Second tenant.</summary>
    public Guid TenantB { get; private set; }

    /// <summary>First project of tenant A.</summary>
    public Guid ProjectA1 { get; private set; }

    /// <summary>Second project of tenant A.</summary>
    public Guid ProjectA2 { get; private set; }

    /// <summary>A project of tenant B.</summary>
    public Guid ProjectB1 { get; private set; }

    /// <summary>A tenant with no llm rows at all (routing falls back to appsettings).</summary>
    public Guid TenantNoRows { get; private set; }

    /// <summary>Seeds the rows.</summary>
    public async Task InitializeAsync()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();

        TenantA = await SeedTenantAsync(connection, $"LlmKeys A {suffix}");
        TenantB = await SeedTenantAsync(connection, $"LlmKeys B {suffix}");
        TenantNoRows = await SeedTenantAsync(connection, $"LlmKeys NoRows {suffix}");
        ProjectA1 = await SeedProjectAsync(connection, TenantA, $"A1 {suffix}");
        ProjectA2 = await SeedProjectAsync(connection, TenantA, $"A2 {suffix}");
        ProjectB1 = await SeedProjectAsync(connection, TenantB, $"B1 {suffix}");
    }

    /// <summary>Nothing to clean up: seeded ids are unique per run.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Builds the real graph with a freshly generated key-encryption key (or none).</summary>
    /// <param name="withKek">Whether to configure a key-encryption key.</param>
    /// <param name="loggerFactory">Receives every log line, so tests can assert no key leaks into logs.</param>
    /// <returns>The graph.</returns>
    public LlmKeysGraph BuildGraph(bool withKek = true, ILoggerFactory? loggerFactory = null)
    {
        loggerFactory ??= NullLoggerFactory.Instance;
        var factory = new TestLlmSettingsFactory();
        var cipher = withKek ? new AesGcmProviderKeyCipher(RandomNumberGenerator.GetBytes(32), "test-kek-1") : null;
        var store = new SqlProviderKeyStore(factory, TimeProvider.System, loggerFactory.CreateLogger<SqlProviderKeyStore>(), cipher, null);
        var cache = new ProviderKeyCache(TimeProvider.System, TimeSpan.FromSeconds(30));
        var settings = new SqlTenantLlmSettingsStore(factory, TimeProvider.System);
        var routing = new DatabaseTenantRoutingTableProvider(
            factory,
            new ConfigurationTenantRoutingTableProvider(Microsoft.Extensions.Options.Options.Create(DefaultAppSettings())),
            TimeProvider.System,
            TimeSpan.FromSeconds(30));
        return new LlmKeysGraph
        {
            Factory = factory,
            Cipher = cipher,
            Store = store,
            Cache = cache,
            Settings = settings,
            SettingsService = new TenantLlmSettingsService(settings, cache, loggerFactory.CreateLogger<TenantLlmSettingsService>()),
            Resolver = new ProviderKeyResolver(store, settings, cache, loggerFactory.CreateLogger<ProviderKeyResolver>()),
            Admin = new ProviderKeyAdminService(store, cache, loggerFactory.CreateLogger<ProviderKeyAdminService>()),
            RoutingAdmin = new RoutingAdminService(new SqlRoutingRouteStore(factory, TimeProvider.System), routing, loggerFactory.CreateLogger<RoutingAdminService>()),
            Routing = routing
        };
    }

    /// <summary>The appsettings-style routing the fallback provider serves.</summary>
    public static AgentPlatform.LlmGateway.Infrastructure.DependencyInjection.LlmRoutingOptions DefaultAppSettings()
    {
        var options = new AgentPlatform.LlmGateway.Infrastructure.DependencyInjection.LlmRoutingOptions();
        options.DefaultChainsByComplexityHint["default"] = new() { new("fake-provider", "appsettings-model") };
        options.ModelAliases["standard"] = new() { new("fake-provider", "appsettings-standard") };
        return options;
    }

    /// <summary>Seeds a workflow version and a running run in a tenant (optionally in a project, optionally started by a user).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The workflow's project, or null.</param>
    /// <param name="startedByUserId">The run's starting user, or null.</param>
    /// <returns>The run id.</returns>
    public static async Task<Guid> SeedRunAsync(Guid tenantId, Guid? projectId, Guid? startedByUserId)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
            VALUES (@WorkflowId, @TenantId, @Name, 'LlmKeysFixture', @DevUserId, SYSUTCDATETIME(), @ProjectId);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@VersionId, @WorkflowId, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @DevUserId, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, StartedByUserId)
            VALUES (@RunId, @TenantId, @VersionId, NULL, 'Running', @Dtf, SYSUTCDATETIME(), @StartedBy);";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", $"llmkeys-{workflowId:N}");
        command.Parameters.AddWithValue("@DevUserId", DevUserId);
        command.Parameters.AddWithValue("@VersionId", versionId);
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@Dtf", $"llmkeys-{runId:N}");
        command.Parameters.Add("@ProjectId", System.Data.SqlDbType.UniqueIdentifier).Value = projectId.HasValue ? projectId.Value : DBNull.Value;
        command.Parameters.Add("@StartedBy", System.Data.SqlDbType.UniqueIdentifier).Value = startedByUserId.HasValue ? startedByUserId.Value : DBNull.Value;
        await command.ExecuteNonQueryAsync();
        return runId;
    }

    /// <summary>Runs a scalar query against the test database.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="sql">The SQL, with @p0.. parameters.</param>
    /// <param name="parameters">The parameter values.</param>
    /// <returns>The first column of the first row.</returns>
    public static async Task<T?> ScalarAsync<T>(string sql, params object[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < parameters.Length; i++)
        {
            command.Parameters.AddWithValue("@p" + i, parameters[i]);
        }

        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    /// <summary>Executes a non-query against the test database.</summary>
    /// <param name="sql">The SQL, with @p0.. parameters.</param>
    /// <param name="parameters">The parameter values.</param>
    public static async Task ExecuteAsync(string sql, params object[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < parameters.Length; i++)
        {
            command.Parameters.AddWithValue("@p" + i, parameters[i]);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> SeedTenantAsync(SqlConnection connection, string name)
    {
        var tenantId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@TenantId, @Name, 'us-dev', SYSUTCDATETIME());
            INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@TenantId, 50, 50000000, 500);";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        await command.ExecuteNonQueryAsync();
        return tenantId;
    }

    private static async Task<Guid> SeedProjectAsync(SqlConnection connection, Guid tenantId, string name)
    {
        var projectId = Guid.NewGuid();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
            VALUES (@ProjectId, @TenantId, @Name, 'LlmKeysFixture', 1, @DevUserId, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        command.Parameters.AddWithValue("@DevUserId", DevUserId);
        await command.ExecuteNonQueryAsync();
        return projectId;
    }
}
