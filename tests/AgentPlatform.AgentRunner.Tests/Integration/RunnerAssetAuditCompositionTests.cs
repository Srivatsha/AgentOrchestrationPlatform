// File: RunnerAssetAuditCompositionTests.cs
// build-platform-audit PA-F15 / QA-13: the secret-binding audit is proven through the Worker's OWN composition, not a hand-built SqlAssetValueSource.
//   * The services are composed the way src/AgentRunner/AgentPlatform.AgentRunner.Worker/Program.cs composes them (AddPlatformAuditing, then
//     AddAgentRunnerInfrastructureCore + AddAgentRunnerWorkerHost, then AddRunnerAuditing); the resolved IAssetValueSource binds a seeded secret asset
//     and exactly one runner.asset.secret-bound row is written for the run.
//   * A composition of the Runner infrastructure WITHOUT the audit port fails to resolve the asset source (and the DTF worker that needs it): a missing
//     port is a start-up failure, never a silent skip that would hand out secret values unaudited.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Infrastructure;

using DurableTask.Core;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

/// <summary>The Worker's composition of the asset source and its audit port; see this file's header.</summary>
public sealed class RunnerAssetAuditCompositionTests : IAsyncLifetime
{
    private readonly SqlTestSupport.RowSet _rows = new();

    /// <summary>Nothing to prepare: the rows are made by each test and removed in <see cref="DisposeAsync"/> (xunit calls IAsyncLifetime, not IAsyncDisposable, on a test class).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the asset this test seeded in the fixed Test Main tenant (queue step 16).</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync() => await _rows.DisposeAsync();

    /// <summary>The configuration the composition reads (test database, a dedicated task hub, loopback Broker and Platform API addresses that are never called).</summary>
    /// <returns>The configuration.</returns>
    private static IConfiguration Configuration() =>
        AgentRunnerTestHostFactory.BuildConfiguration($"assetaudit-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1");

    /// <summary>Composes the services as the Worker's Program.cs does, optionally leaving out the audit registrations.</summary>
    /// <param name="withAuditing">Whether AddPlatformAuditing and AddRunnerAuditing are called.</param>
    /// <returns>The built provider.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Logging and options, as the generic host provides them.
    /// 2. AddPlatformAuditing (when asked), then the infrastructure core and the worker host, then AddRunnerAuditing (when asked): Program.cs's order.
    /// </remarks>
    private static ServiceProvider Compose(bool withAuditing)
    {
        var configuration = Configuration();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.AddSingleton(configuration);
        if (withAuditing)
        {
            services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        }

        services.AddTestHostEnvironment("Development"); // SE-D04: the Runner reads its environment from IHostEnvironment only
        services.AddAgentRunnerInfrastructureCore(configuration, "Development");
        services.AddAgentRunnerWorkerHost();
        if (withAuditing)
        {
            services.AddRunnerAuditing();
        }

        return services.BuildServiceProvider();
    }

    /// <summary>Seeds a tenant-level secret Text asset (a name unique to the call) in the fixed Test Main tenant.</summary>
    /// <returns>The tenant, the asset id, the asset name and its value.</returns>
    private async Task<(Guid TenantId, Guid AssetId, string Name, string Value)> SeedAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        var assetId = Guid.NewGuid();
        var name = "ComposeTok" + Guid.NewGuid().ToString("N")[..6];
        _rows.AddAssets(tenantId, name);
        var value = "tok-" + Guid.NewGuid().ToString("N");
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, IsSecret) VALUES (@A, @T, NULL, @N, 1, @V, 1);";
        command.Parameters.AddWithValue("@A", assetId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@V", value);
        await command.ExecuteNonQueryAsync();
        return (tenantId, assetId, name, value);
    }

    /// <summary>Reads the secret-bound rows of one run.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>Each row's tenant, principal type and attributes.</returns>
    private static async Task<List<(Guid? TenantId, string PrincipalType, string Attributes)>> RowsAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT TenantId, PrincipalType, Attributes FROM audit.AuditEvents WHERE RunId = @r AND EventType = 'runner.asset.secret-bound'", connection);
        command.Parameters.AddWithValue("@r", runId);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(Guid?, string, string)>();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>The Worker's composition: the resolved asset source binds the secret and writes exactly one secret-bound row for the run.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task WorkerComposition_AssetSource_AuditsTheSecretBinding()
    {
        await using var provider = Compose(withAuditing: true);
        var source = provider.GetRequiredService<IAssetValueSource>();
        var (tenantId, assetId, name, value) = await SeedAsync();
        var runId = Guid.NewGuid();

        var found = await source.ResolveForRunAsync(tenantId, null, runId, new[] { name }, CancellationToken.None);

        Assert.Equal((AssetBindingKind.Value, true), (found[name].Kind, found[name].IsSecret));
        Assert.Contains(value, found[name].ValueJson, StringComparison.Ordinal);
        var row = Assert.Single(await RowsAsync(runId));
        Assert.Equal((tenantId, "Service"), (row.TenantId!.Value, row.PrincipalType));
        Assert.Contains(assetId.ToString(), row.Attributes, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(value, row.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain(name, row.Attributes, StringComparison.Ordinal);
    }

    /// <summary>Without the audit port the asset source and the DTF worker fail to resolve; nothing is silently skipped.</summary>
    [Fact]
    public void CompositionWithoutTheAuditPort_FailsToResolve()
    {
        using var provider = Compose(withAuditing: false);

        var source = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IAssetValueSource>());
        Assert.Contains(nameof(IAssetSecretBindingAudit), source.Message, StringComparison.Ordinal);
        var worker = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<TaskHubWorker>());
        Assert.Contains(nameof(IAssetSecretBindingAudit), worker.Message, StringComparison.Ordinal);
    }
}
