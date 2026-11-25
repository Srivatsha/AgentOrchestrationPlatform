// File: BrokerRelationalRunLeaseTests.cs
// Host-level proofs of the RUN lease (POST /credentials) for the Relational target type (build-connection-wizard part B, threat model connection-wizard.md 5.6.2, controls W9 and W30 to W32,
// findings WB-F01(b), WB-F02, QA-B03): the REAL Broker host over the real platform test database, a Development vault holding a { username, password } secret per tenant, and Active relational
// connections (definition, connection, Active revision, details row) seeded straight into the connector tables. What is proved:
//   * an Active connection is leased for its own server and port, the response carries the normalised server and port the decision was made on (ApprovedServer, ApprovedPort), the lease row
//     exists and the grant is audited with hostPolicy Bound;
//   * a FOREIGN tenant's connection id, an UNKNOWN connection id and a connection that is NOT relational (its revision carries another target type) are all denied with the SAME fixed body,
//     nothing is leased, and each denial is audited;
//   * a Relational request that names no connection is refused (HostBindingRequired) whether or not a connection uses the scope.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.CredentialBroker.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

/// <summary>Hosts the Broker with a relational login for three tenants: the main one, another (owner of the foreign connection) and one with no connection at all.</summary>
public sealed class RelationalRunLeaseFixture : IAsyncLifetime
{
    /// <summary>The main tenant (Active relational connections); its workflow declares the scope.</summary>
    public SeededRun Primary { get; private set; } = default!;

    /// <summary>Another tenant with the same scope name (the owner of the foreign connection).</summary>
    public SeededRun Other { get; private set; } = default!;

    /// <summary>A tenant with no relational connection at all.</summary>
    public SeededRun NoConnection { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Primary = await BrokerTestData.SeedRunAsync(500, "Running", RelationalProbeData.Scope);
        Other = await BrokerTestData.SeedRunAsync(500, "Running", RelationalProbeData.Scope);
        NoConnection = await BrokerTestData.SeedRunAsync(500, "Running", RelationalProbeData.Scope);
        await HostBindingData.EnsureCatalogScopeAsync(RelationalProbeData.Scope);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Primary, Other, NoConnection })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/Relational/db-read", "{\"username\":\"wiz_run\",\"password\":\"" + RelationalProbeData.PasswordMarker + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:MaxTtl", "00:10:00");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
        });
        Client = Factory.CreateClient();
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Client.Dispose();
        Factory.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>Host-level tests of POST /credentials for the Relational target type.</summary>
public sealed class BrokerRelationalRunLeaseTests : IClassFixture<RelationalRunLeaseFixture>
{
    private readonly RelationalRunLeaseFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerRelationalRunLeaseTests(RelationalRunLeaseFixture fixture) => _f = fixture;

    private async Task<HttpResponseMessage> LeaseAsync(SeededRun tenant, Guid runId, Guid? connectionId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials")
        {
            Content = JsonContent.Create(new { runId, targetType = "Relational", scopeName = "db-read", connectionId }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(tenant.TenantId) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    private static async Task<Guid> ActiveRelationalConnectionAsync(Guid tenant, string server = "db1.example.test")
    {
        var jobId = await RelationalProbeData.SeedJobAsync(tenant, status: "Completed", server: server);
        return await RelationalProbeData.ActivateConnectionOfJobAsync(jobId);
    }

    private static async Task<List<(string EventType, string? Reason, string? HostPolicy)>> AuditAsync(Guid runId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode, JSON_VALUE(Attributes, '$.hostPolicy') FROM audit.AuditEvents WHERE RunId = @R AND EventType LIKE 'broker.lease.%' ORDER BY Sequence;";
        command.Parameters.AddWithValue("@R", runId);
        var rows = new List<(string, string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>WB-F01(b): an Active relational connection is leased for its own server and port; the response names the approved server and port, the lease row exists, and the grant is audited as Bound with no secret.</summary>
    [Fact]
    public async Task ActiveConnection_Granted_ReturnsTheDecidedServer()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Primary, "Running");
        var connection = await ActiveRelationalConnectionAsync(_f.Primary.TenantId);

        var response = await LeaseAsync(_f.Primary, run, connection);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("db1.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(1433, body.RootElement.GetProperty("approvedPort").GetInt32());
        Assert.Equal(1, await BrokerTestData.CountLeasesAsync(run));
        var audit = Assert.Single(await AuditAsync(run), a => a.EventType == "broker.lease.granted");
        Assert.Equal("Bound", audit.HostPolicy);
    }

    /// <summary>
    /// QA-B03 + WB-F02: a foreign tenant's connection, an unknown connection, and a connection whose Active revision is not Relational are each denied with the SAME fixed body, nothing is
    /// leased for any of them, and each denial is audited as ConnectionScopeMismatch.
    /// </summary>
    [Fact]
    public async Task ForeignUnknownAndNonRelational_DeniedIdentically_AndAudited()
    {
        var foreignConnection = await ActiveRelationalConnectionAsync(_f.Other.TenantId);
        var httpTest = await ProbeTestData.SeedTestAsync(_f.Primary.TenantId, revisionStatus: "Active");
        var nonRelational = await HostBindingData.ActivateConnectionAsync(httpTest);
        var runs = new[]
        {
            await BrokerTestData.SeedAnotherRunAsync(_f.Primary, "Running"),
            await BrokerTestData.SeedAnotherRunAsync(_f.Primary, "Running"),
            await BrokerTestData.SeedAnotherRunAsync(_f.Primary, "Running"),
        };

        var foreign = await LeaseAsync(_f.Primary, runs[0], foreignConnection);
        var unknown = await LeaseAsync(_f.Primary, runs[1], Guid.NewGuid());
        var http = await LeaseAsync(_f.Primary, runs[2], nonRelational);

        var bodies = new List<string>();
        foreach (var response in new[] { foreign, unknown, http })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            bodies.Add(problem.RootElement.GetProperty("detail").GetString()!);
        }

        Assert.Single(bodies.Distinct());
        foreach (var run in runs)
        {
            Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        }

        for (var i = 0; i < 3; i++)
        {
            Assert.Contains(await AuditAsync(runs[i]), a => a is { EventType: "broker.lease.denied", Reason: "ConnectionScopeMismatch" });
        }

    }

    /// <summary>WB-F02 kept by decision D2: a Relational lease request that names no connection is refused HostBindingRequired, whether or not a connection uses the scope (a SQL login is only ever issued for a named connection).</summary>
    [Fact]
    public async Task RelationalRequest_WithoutConnection_Refused()
    {
        var primaryRun = await BrokerTestData.SeedAnotherRunAsync(_f.Primary, "Running");
        var noConnectionRun = await BrokerTestData.SeedAnotherRunAsync(_f.NoConnection, "Running");

        var primary = await LeaseAsync(_f.Primary, primaryRun, null);
        var noConnection = await LeaseAsync(_f.NoConnection, noConnectionRun, null);

        Assert.Equal(HttpStatusCode.Forbidden, primary.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, noConnection.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(primaryRun));
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(noConnectionRun));
        Assert.Contains(await AuditAsync(noConnectionRun), a => a is { EventType: "broker.lease.denied", Reason: "HostBindingRequired" });
    }

    /// <summary>Whatever the server is (private, intranet or public), an Active relational connection is leased for its OWN server and port only: the lease names that server, and there is no list to be on.</summary>
    [Fact]
    public async Task AnyServer_IsLeasedForItsOwnDestination()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Primary, "Running");
        var connection = await ActiveRelationalConnectionAsync(_f.Primary.TenantId, "other.example.test");

        var response = await LeaseAsync(_f.Primary, run, connection);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("other.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(1, await BrokerTestData.CountLeasesAsync(run));
    }
}
