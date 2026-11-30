// File: AssetSecretBindingAuditTests.cs
// build-platform-audit PA-F04: binding a SECRET asset into a run is a REQUIRED audit write, made before the value is handed over. Proven under the real
// Durable Task Framework (real WorkflowOrchestration, real graph source, real ResolveAssetsActivity) over the real SqlAssetValueSource composed with the
// Runner's own audit registrations (AddPlatformAuditing + AddRunnerAuditing, the Worker's composition) and the real audit store:
//   * success: the node receives the value, and exactly one runner.asset.secret-bound row is written (tenant, run, asset id, the Runner's service client),
//     holding neither the value nor the asset name;
//   * the audit store fails for that event: the run ends without the value ("Could not look up the assets"), the node never runs, and no row exists.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;

using DurableTask.Core;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>The required audit of a secret asset binding; see this file's header.</summary>
public sealed class AssetSecretBindingAuditTests : IAsyncLifetime
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly SqlTestSupport.RowSet _rows = new();

    /// <summary>Nothing to prepare: the rows are made by each test and removed in <see cref="DisposeAsync"/> (xunit calls IAsyncLifetime, not IAsyncDisposable, on a test class).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the asset, workflow and run rows this test seeded in the fixed Test Main tenant (queue step 16).</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync() => await _rows.DisposeAsync();

    /// <summary>A store that fails every append of one event type and passes the rest to the real store.</summary>
    private sealed class FailingStore : IAuditStore
    {
        private readonly IAuditStore _inner;

        public FailingStore(IAuditStore inner) => _inner = inner;

        public Task<AuditRecord> AppendAsync(AuditRecordDraft draft, CancellationToken cancellationToken) =>
            draft.Template.EventType == AssetSecretBindingAuditEventTypes.SecretBound
                ? throw new AuditWriteException(AuditWriteFailure.StoreFailure, "Simulated audit store failure.")
                : _inner.AppendAsync(draft, cancellationToken);

        public Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken) => _inner.QueryAsync(query, cancellationToken);

        public IAsyncEnumerable<AuditRecord> ReadChainAsync(int chainId, long? fromSequence, long? toSequence, CancellationToken cancellationToken) => _inner.ReadChainAsync(chainId, fromSequence, toSequence, cancellationToken);

        public Task<AuditAnchor?> GetAnchorAsync(int chainId, CancellationToken cancellationToken) => _inner.GetAnchorAsync(chainId, cancellationToken);

        public Task<(AuditPurgeResult Result, AuditRecord? PurgeEvent)> PurgeAsync(DateTime cutoffUtc, Func<AuditPurgeResult, AuditRecordDraft> buildEvent, CancellationToken cancellationToken) => _inner.PurgeAsync(cutoffUtc, buildEvent, cancellationToken);
    }

    /// <summary>The Runner's audit composition (as the Worker's Program.cs registers it), optionally with a failing store.</summary>
    private static ServiceProvider RunnerAudit(bool failing)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.AddSingleton<IConfiguration>(configuration);
        services.Configure<ServiceAuthOptions>(o => o.ClientId = "agent-runner");
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
        if (failing)
        {
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new FailingStore(ActivatorUtilities.CreateInstance<SqlAuditStore>(sp))));
        }

        return services.BuildServiceProvider();
    }

    /// <summary>Seeds a secret Text asset (a name unique to this call, in the fixed Test Main tenant) and a promoted workflow whose node binds it.</summary>
    private async Task<(Guid TenantId, Guid AssetId, Guid VersionId, string Value, string Name)> SeedAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        var value = "tok-" + Guid.NewGuid().ToString("N");
        var name = "SecretTok" + Guid.NewGuid().ToString("N")[..8];
        _rows.AddAssets(tenantId, name);
        var assetId = Guid.NewGuid();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, IsSecret) VALUES (@A, @T, NULL, @N, 1, @V, 1);";
            command.Parameters.AddWithValue("@A", assetId);
            command.Parameters.AddWithValue("@T", tenantId);
            command.Parameters.AddWithValue("@N", name);
            command.Parameters.AddWithValue("@V", value);
            await command.ExecuteNonQueryAsync();
        }

        var (_, versionId) = await SeedWorkflowAsync(connection, tenantId, Guid.NewGuid(), "call",
            new[] { N("call", "toolkit.http", ("Url", "https://x.test/"), ("Body", "Bearer {{assets." + name + "}}")), N("end", "terminal") },
            new[] { E("call", "end") }, rows: _rows);
        return (tenantId, assetId, versionId, value, name);
    }

    private static async Task<List<Dictionary<string, object?>>> RowsAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT * FROM audit.AuditEvents WHERE RunId = @r AND EventType = 'runner.asset.secret-bound' ORDER BY Sequence", connection);
        command.Parameters.AddWithValue("@r", runId);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Success: the value reaches the node, and one row records tenant, run and asset id (never the value or the name).</summary>
    [Fact]
    public async Task SecretAssetBinding_IsAudited_BeforeTheValueIsDelivered()
    {
        await using var audit = RunnerAudit(failing: false);
        var toolkit = new RecordingToolkitExecutor();
        var source = new SqlAssetValueSource(SqlTestSupport.ConnectionString, NullLogger<SqlAssetValueSource>.Instance, audit.GetRequiredService<IAssetSecretBindingAudit>());
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { toolkit }, source);
        var (tenantId, assetId, versionId, value, name) = await SeedAsync();
        var runId = Guid.NewGuid();

        var outcome = await host.RunAsync(runId, versionId, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Equal("Bearer " + value, Assert.Single(toolkit.Calls, c => c.RunId == runId).Properties["Body"]);

        var row = Assert.Single(await RowsAsync(runId));
        Assert.Equal(("Granted", "Service", "agent-runner", tenantId), ((string?)row["Outcome"], (string?)row["PrincipalType"], (string?)row["ClientId"], (Guid)row["TenantId"]!));
        Assert.Contains(assetId.ToString(), (string)row["Attributes"]!, StringComparison.OrdinalIgnoreCase);
        var allText = string.Join("|", row.Values.Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.DoesNotContain(value, allText, StringComparison.Ordinal);
        Assert.DoesNotContain(name, allText, StringComparison.Ordinal);
    }

    /// <summary>Fail closed: with the audit store failing, the run ends without the value, the node never runs, and no row exists.</summary>
    [Fact]
    public async Task SecretAssetBinding_WhenTheAuditFails_DeliversNoValue()
    {
        await using var audit = RunnerAudit(failing: true);
        var toolkit = new RecordingToolkitExecutor();
        var source = new SqlAssetValueSource(SqlTestSupport.ConnectionString, NullLogger<SqlAssetValueSource>.Instance, audit.GetRequiredService<IAssetSecretBindingAudit>());
        await using var host = await InProcessDtfHost.StartAsync(new INodeExecutor[] { toolkit }, source);
        var (_, _, versionId, value, _) = await SeedAsync();
        var runId = Guid.NewGuid();

        var outcome = await host.RunAsync(runId, versionId, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("Could not look up the assets", outcome.Output.OutputSummary, StringComparison.Ordinal);
        Assert.DoesNotContain(toolkit.Calls, c => c.RunId == runId);
        Assert.DoesNotContain(value, outcome.RawOutput ?? string.Empty, StringComparison.Ordinal);
        Assert.Empty(await RowsAsync(runId));
    }
}
