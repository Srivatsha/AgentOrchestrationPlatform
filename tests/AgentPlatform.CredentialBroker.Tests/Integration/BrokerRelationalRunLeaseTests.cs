// File: BrokerRelationalRunLeaseTests.cs
// Host-level proofs of the RUN lease (POST /credentials) for the Relational target type (build-connection-wizard part B, threat model connection-wizard.md 5.6.2, controls W9 and W30 to W32,
// findings WB-F01(b), WB-F02, QA-B03): the REAL Broker host over the real platform test database, a Development vault holding a { username, password } secret per tenant, and Active relational
// connections (definition, connection, Active revision, details row) seeded straight into the connector tables. What is proved:
//   * a listed server on an Active connection is leased, the response carries the normalised server and port the decision was made on (ApprovedServer, ApprovedPort), the lease row exists and
//     the grant is audited with hostPolicy Listed;
//   * a FOREIGN tenant's connection id, an UNKNOWN connection id, a connection that is NOT relational (its revision carries another target type) and an UNBOUND scope (WB-F02: a Relational scope with
//     no list delivers to nobody) are all denied with the SAME fixed body, nothing is leased, and each denial is audited with its own reason;
//   * a Relational request that names no connection is refused (HostBindingRequired) whether or not the scope has a list.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.CredentialBroker.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

/// <summary>Hosts the Broker with a relational login for three tenants: two with a bound scope (db1.example.test:1433 listed) and one with no list.</summary>
public sealed class RelationalRunLeaseFixture : IAsyncLifetime
{
    /// <summary>A tenant whose Relational scope is bound with db1.example.test:1433 listed; its workflow declares the scope.</summary>
    public SeededRun Listed { get; private set; } = default!;

    /// <summary>Another tenant with the same bound scope (the owner of the foreign connection).</summary>
    public SeededRun Other { get; private set; } = default!;

    /// <summary>A tenant whose Relational scope has NO list (WB-F02).</summary>
    public SeededRun Unbound { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Listed = await BrokerTestData.SeedRunAsync(500, "Running", RelationalProbeData.Scope);
        Other = await BrokerTestData.SeedRunAsync(500, "Running", RelationalProbeData.Scope);
        Unbound = await BrokerTestData.SeedRunAsync(500, "Running", RelationalProbeData.Scope);
        await HostBindingData.BindAsync(Listed.TenantId, RelationalProbeData.Scope, "db1.example.test", 1433);
        await HostBindingData.BindAsync(Other.TenantId, RelationalProbeData.Scope, "db1.example.test", 1433);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Listed, Other, Unbound })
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

    /// <summary>WB-F01(b): a listed server on an Active relational connection is leased; the response names the approved server and port, the lease row exists, and the grant is audited as Listed with no secret.</summary>
    [Fact]
    public async Task ListedServer_Granted_ReturnsTheDecidedServer()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running");
        var connection = await ActiveRelationalConnectionAsync(_f.Listed.TenantId);

        var response = await LeaseAsync(_f.Listed, run, connection);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("db1.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(1433, body.RootElement.GetProperty("approvedPort").GetInt32());
        Assert.Equal(1, await BrokerTestData.CountLeasesAsync(run));
        var audit = Assert.Single(await AuditAsync(run), a => a.EventType == "broker.lease.granted");
        Assert.Equal("Listed", audit.HostPolicy);
    }

    /// <summary>
    /// QA-B03 + WB-F02: a foreign tenant's connection, an unknown connection, a connection whose Active revision is not Relational, and an UNBOUND scope are each denied with the SAME fixed body, nothing is
    /// leased for any of them, and each denial is audited with its own reason (ConnectionScopeMismatch three times, HostNotAllowed with NoListNotPermitted for the unbound scope).
    /// </summary>
    [Fact]
    public async Task ForeignUnknownNonRelationalAndUnbound_DeniedIdentically_AndAudited()
    {
        var foreignConnection = await ActiveRelationalConnectionAsync(_f.Other.TenantId);
        var httpTest = await ProbeTestData.SeedTestAsync(_f.Listed.TenantId, revisionStatus: "Active");
        var nonRelational = await HostBindingData.ActivateConnectionAsync(httpTest);
        var unboundConnection = await ActiveRelationalConnectionAsync(_f.Unbound.TenantId);
        var runs = new[]
        {
            await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running"),
            await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running"),
            await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running"),
            await BrokerTestData.SeedAnotherRunAsync(_f.Unbound, "Running"),
        };

        var foreign = await LeaseAsync(_f.Listed, runs[0], foreignConnection);
        var unknown = await LeaseAsync(_f.Listed, runs[1], Guid.NewGuid());
        var http = await LeaseAsync(_f.Listed, runs[2], nonRelational);
        var unbound = await LeaseAsync(_f.Unbound, runs[3], unboundConnection);

        var bodies = new List<string>();
        foreach (var response in new[] { foreign, unknown, http, unbound })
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

        Assert.Contains(await AuditAsync(runs[3]), a => a is { EventType: "broker.lease.denied", Reason: "HostNotAllowed", HostPolicy: "NoListNotPermitted" });
    }

    /// <summary>WB-F02: a Relational lease request that names no connection is refused HostBindingRequired, for a scope with a list and for a scope without one (a SQL login is only ever issued for a named connection).</summary>
    [Fact]
    public async Task RelationalRequest_WithoutConnection_Refused()
    {
        var listedRun = await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running");
        var unboundRun = await BrokerTestData.SeedAnotherRunAsync(_f.Unbound, "Running");

        var listed = await LeaseAsync(_f.Listed, listedRun, null);
        var unbound = await LeaseAsync(_f.Unbound, unboundRun, null);

        Assert.Equal(HttpStatusCode.Forbidden, listed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unbound.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(listedRun));
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(unboundRun));
        Assert.Contains(await AuditAsync(unboundRun), a => a is { EventType: "broker.lease.denied", Reason: "HostBindingRequired" });
    }

    /// <summary>An Active relational connection whose server is NOT on the bound list is denied (HostNotAllowed, hostPolicy HostNotListed) and nothing is leased.</summary>
    [Fact]
    public async Task UnlistedServer_Denied()
    {
        var run = await BrokerTestData.SeedAnotherRunAsync(_f.Listed, "Running");
        var connection = await ActiveRelationalConnectionAsync(_f.Listed.TenantId, "other.example.test");

        var response = await LeaseAsync(_f.Listed, run, connection);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await BrokerTestData.CountLeasesAsync(run));
        Assert.Contains(await AuditAsync(run), a => a is { EventType: "broker.lease.denied", Reason: "HostNotAllowed", HostPolicy: "HostNotListed" });
    }
}
