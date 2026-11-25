// File: ConnectorSecretDeliveryAuditTests.cs
// The Runner's audit helper for secret delivery (build-connector-credentials part 1b), exercised through the REAL composition the Worker uses
// (AddPlatformAuditing + AddRunnerAuditing) against the test database: a delivery writes runner.connector.secret-delivered with the run, tenant, node,
// target system, scope and lease as typed columns and the connector id and placement as attributes, attributed to the Runner's service client for the run's
// tenant; a failed delivery is recorded as an Error with its reason; a secret-shaped label fails the write (required) or is swallowed (best effort);
// and no value of any kind is in the row. Part 2 calls this helper at the delivery point.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Tests of the Runner's secret-delivery audit helper.</summary>
public sealed class ConnectorSecretDeliveryAuditTests
{
    private static ServiceProvider Build()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions<ServiceAuthOptions>().Configure(o => o.ClientId = "agent-runner");
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
        return services.BuildServiceProvider();
    }

    private static async Task<Dictionary<string, object?>> RowAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT * FROM audit.AuditEvents WHERE RunId = @r AND EventType = 'runner.connector.secret-delivered'", connection);
        command.Parameters.AddWithValue("@r", runId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var row = new Dictionary<string, object?>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }

        Assert.False(await reader.ReadAsync());
        return row;
    }

    /// <summary>A delivery is recorded with every typed column, the Runner's client for the tenant, and the Runner's own called side.</summary>
    [Fact]
    public async Task ADelivery_IsRecordedWithoutAnyValue()
    {
        await using var provider = Build();
        var audit = provider.GetRequiredService<IConnectorSecretDeliveryAudit>();
        var (tenant, run, lease) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await audit.RecordAsync(new ConnectorSecretDelivery(tenant, run, "node-7", "http-api-tool", "http-api", "payments-read", lease, Delivered: true, Placement: "header"), required: true);

        var row = await RowAsync(run);
        Assert.Equal(("credentials", "Granted"), ((string?)row["Category"], (string?)row["Outcome"]));
        Assert.Equal(tenant, row["TenantId"]);
        Assert.Equal(("node-7", "http-api", "payments-read", (Guid?)lease), ((string?)row["NodeId"], (string?)row["TargetSystem"], (string?)row["ScopeName"], (Guid?)row["LeaseId"]));
        Assert.Equal("{\"connectorId\":\"http-api-tool\",\"placement\":\"header\"}", row["Attributes"]);
        Assert.Equal(("Service", "agent-runner"), ((string?)row["PrincipalType"], (string?)row["ClientId"]));
        Assert.Equal(run.ToString("D"), row["CorrelationId"]);
        Assert.Equal(Environment.MachineName, row["CalledMachine"]);
        Assert.Equal("agent-runner-worker", row["CalledService"]);
        Assert.Null(row["CallerIp"]);
        Assert.Null(row["ReasonCode"]);
    }

    /// <summary>A delivery that failed is an Error with its fixed reason code.</summary>
    [Fact]
    public async Task AFailedDelivery_IsAnErrorWithItsReason()
    {
        await using var provider = Build();
        var run = Guid.NewGuid();
        await provider.GetRequiredService<IConnectorSecretDeliveryAudit>().RecordAsync(
            new ConnectorSecretDelivery(Guid.NewGuid(), run, "node-1", "tool", "http-api", "scope-a", null, Delivered: false, ReasonCode: "LeaseDenied"), required: false);
        var row = await RowAsync(run);
        Assert.Equal(("Error", "LeaseDenied"), ((string?)row["Outcome"], (string?)row["ReasonCode"]));
        Assert.Null(row["LeaseId"]);
    }

    /// <summary>A secret-shaped label fails a required write and is swallowed (logged) on a best-effort one; nothing is stored either way.</summary>
    [Fact]
    public async Task ASecretShapedLabel_IsRefused()
    {
        await using var provider = Build();
        var audit = provider.GetRequiredService<IConnectorSecretDeliveryAudit>();
        var run = Guid.NewGuid();
        var delivery = new ConnectorSecretDelivery(Guid.NewGuid(), run, "node-1", "password=hunter2", "http-api", "scope-a", null, Delivered: true);

        var ex = await Assert.ThrowsAsync<AuditWriteException>(() => audit.RecordAsync(delivery, required: true));
        Assert.Equal(AuditWriteFailure.Refused, ex.Reason);
        await audit.RecordAsync(delivery, required: false);

        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT COUNT(*) FROM audit.AuditEvents WHERE RunId = @r", connection);
        command.Parameters.AddWithValue("@r", run);
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);
    }
}
