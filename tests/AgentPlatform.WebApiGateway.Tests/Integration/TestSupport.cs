// File: TestSupport.cs
// Shared helpers for the Integration/ test suite - every test in this folder runs against the
// real local SQL Server instance at .\SRI, database AgentPlatformDev (the same database every
// other Tier 1/2 chunk's own real-infrastructure tests use), a real Durable Task Framework task
// hub, and the REAL, unmodified production DI wiring (AddMultiTenancy/AddWorkflowRegistry/
// AddWebApiGatewayCore) - never a hand-rolled substitute for the composition root.
//
// The one test-only piece is FixedTenantResolutionStrategy: AgentPlatform.MultiTenancy's own
// design already anticipates exactly this need (ClaimBasedTenantResolutionStrategy is tried
// first and returns null with no HttpContext.User claims; AddTenantResolutionStrategy<T>()
// appends a fallback strategy tried only after it - this chunk's own OCP extension point, not a
// bypass of it). Running the real TenantResolutionMiddleware.InvokeAsync end to end (rather than
// hand-constructing a fixed ITenantContextAccessor, as build-workflow-registry's own tests do at
// the single-DbContext level) additionally proves this component's and the Registry's DbContexts
// share the correctly-populated ambient tenant within one request-shaped scope.

using System.Data;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.MultiTenancy.Infrastructure.Middleware;
using AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Shared connection string, DI wiring, and tenant/workflow fixture helpers for real-infrastructure integration tests.</summary>
public static class TestSupport
{
    /// <summary>The real local SQL Server instance/database every Tier 1/2 chunk's own tests already run against.</summary>
    public const string ConnectionString = @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>
    /// The Durable Task schema every Gateway test dispatches into. Deliberately NOT the shared
    /// <c>dt</c> schema: the SQL provider does not partition by task hub name, so runs these tests
    /// leave Pending on <c>dt</c> are claimed (and failed) by any Agent Runner worker on the same
    /// database - e.g. the one the dev stack now runs. A private schema nobody serves keeps test
    /// instances inert, and keeps a dev worker's real runs safe from test noise.
    /// </summary>
    public const string DtfSchemaName = "dtgwtests";

    /// <summary>
    /// Creates <see cref="DtfSchemaName"/> if needed. Host-based tests get this from the Gateway's
    /// own DurableTaskSchemaEnsureHostedService; the plain DI container below never starts hosted
    /// services, so it must do it explicitly before the first dispatch.
    /// </summary>
    private static void EnsureDtfSchema()
    {
        var service = new DurableTask.SqlServer.SqlOrchestrationService(
            new DurableTask.SqlServer.SqlOrchestrationServiceSettings(ConnectionString, "AgentPlatformGatewayTests", DtfSchemaName));
        service.CreateIfNotExistsAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Builds the real production DI container (AddMultiTenancy + AddWorkflowRegistry +
    /// AddWebApiGatewayCore, exactly as Api/Program.cs wires them), plus a test-only fallback
    /// tenant resolution strategy.
    /// </summary>
    public static ServiceProvider BuildServiceProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Gateway"] = ConnectionString,
                ["ConnectionStrings:WorkflowRegistry"] = ConnectionString,
                ["DurableTask:TaskHubName"] = "AgentPlatformGatewayTests",
                ["DurableTask:SchemaName"] = DtfSchemaName,
                ["Gateway:Environment"] = "Dev"
            })
            .Build();

        EnsureDtfSchema();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWebApiGatewayCore(configuration);
        services.AddTenantResolutionStrategy<FixedTenantResolutionStrategy>();

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Runs <paramref name="body"/> with the ambient tenant resolved to <paramref name="tenantId"/>,
    /// via the real TenantResolutionMiddleware and a fresh DI scope - every service
    /// <paramref name="body"/> resolves from the given <see cref="IServiceProvider"/> sees the
    /// same, correctly populated ambient tenant.
    /// </summary>
    public static async Task RunAsTenantAsync(IServiceProvider root, Guid tenantId, Func<IServiceProvider, Task> body)
    {
        using var scope = root.CreateScope();
        var scopedProvider = scope.ServiceProvider;

        FixedTenantResolutionStrategy.CurrentTestTenantId.Value = tenantId;
        try
        {
            var middleware = new TenantResolutionMiddleware(_ => body(scopedProvider), NullLogger<TenantResolutionMiddleware>.Instance);
            var strategies = scopedProvider.GetServices<ITenantResolutionStrategy>();
            var accessor = scopedProvider.GetRequiredService<TenantContextAccessor>();
            var httpContext = new DefaultHttpContext();

            await middleware.InvokeAsync(httpContext, strategies, accessor).ConfigureAwait(false);
        }
        finally
        {
            FixedTenantResolutionStrategy.CurrentTestTenantId.Value = null;
        }
    }

    /// <summary>
    /// Inserts a fresh, throwaway tenant (+ its required TenantQuotas row) and a throwaway author
    /// user, via real parameterized SQL against the shared dev database - never a duplicate of
    /// build-data-model-migrations' own dev seed rows.
    /// </summary>
    /// <returns>The new tenant and author user ids.</returns>
    public static async Task<(Guid TenantId, Guid AuthorUserId)> CreateTestTenantAsync()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@TenantId, @Name, 'US');";
            command.Parameters.AddWithValue("@TenantId", tenantId);
            command.Parameters.AddWithValue("@Name", $"WebApiGatewayTests {tenantId:N}");
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO tenancy.TenantQuotas (TenantId) VALUES (@TenantId);";
            command.Parameters.AddWithValue("@TenantId", tenantId);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@UserId, @Email, @Subject, 'WebApiGateway Test Author');";
            command.Parameters.AddWithValue("@UserId", userId);
            command.Parameters.AddWithValue("@Email", $"{userId:N}@webapigateway.tests.local");
            command.Parameters.AddWithValue("@Subject", $"webapigateway-test-{userId:N}");
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        return (tenantId, userId);
    }

    /// <summary>Test-only fallback <see cref="ITenantResolutionStrategy"/> - see this file's own header.</summary>
    public sealed class FixedTenantResolutionStrategy : ITenantResolutionStrategy
    {
        /// <summary>The tenant the next <see cref="TryResolveAsync"/> call resolves to - set by <see cref="RunAsTenantAsync"/>.</summary>
        public static readonly AsyncLocal<Guid?> CurrentTestTenantId = new();

        /// <inheritdoc />
        public Task<TenantId?> TryResolveAsync(HttpContext context) =>
            Task.FromResult(CurrentTestTenantId.Value is { } id ? new TenantId(id) : (TenantId?)null);
    }
}
