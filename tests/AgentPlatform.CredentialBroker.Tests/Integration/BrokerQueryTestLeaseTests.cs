// File: BrokerQueryTestLeaseTests.cs
// Host-level proofs of the relational QUERY TEST lease (build-project-connections part b, slice B2a; security review SE-B01(2), SE-B02, SE-B03(2)): the REAL Broker host (in process, over the real
// platform test database AGENTPLATFORM_TEST_DATABASE, a Development vault, job rows seeded straight into connectors.RelationalIntrospectionJobs). What is proved:
//   * a QueryTest job row forged by SQL onto a DRAFT revision is denied with the single ProbeNotAvailable answer, no lease is issued and an audit row exists (SE-B01(2));
//   * a QueryTest job on an ACTIVE revision is leased, and the grant audit row carries purpose = QueryTest (SE-B02);
//   * query test leases have their own per-tenant hourly cap (QueryTestMaxPerTenantPerHour): the request past the cap is denied QueryTestCapExceeded and audited, while the probe cap, the tenant's
//     run quota, a Test probe and a run lease are all unaffected by the burst (SE-B03(2));
//   * the default cap is 100 and configuration can only lower it.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

/// <summary>Hosts the Broker with low caps (query tests 3, probes 2, run quota 3) for one tenant so the cap behaviour is provable with a short burst.</summary>
public sealed class QueryTestLeaseFixture : IAsyncLifetime
{
    /// <summary>The query test cap the host is configured with.</summary>
    public const int QueryTestCap = 3;

    /// <summary>The tenant used by the cap tests (run quota 3, its own scope login).</summary>
    public SeededRun Capped { get; private set; } = default!;

    /// <summary>A second tenant for the grant and Draft tests (so the cap burst never touches it).</summary>
    public SeededRun Plain { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Capped = await BrokerTestData.SeedRunAsync(3, "Running", RelationalProbeData.Scope);
        Plain = await BrokerTestData.SeedRunAsync(500, "Running", RelationalProbeData.Scope);
        await HostBindingData.EnsureCatalogScopeAsync(RelationalProbeData.Scope);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Capped, Plain })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/Relational/db-read", "{\"username\":\"qt_probe\",\"password\":\"" + RelationalProbeData.PasswordMarker + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:MaxTtl", "00:10:00");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            builder.UseSetting("CredentialBrokerPolicy:QueryTestMaxPerTenantPerHour", QueryTestCap.ToString());
            builder.UseSetting("CredentialBrokerPolicy:ProbeMaxPerTenantPerHour", "2");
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

/// <summary>Host-level tests of POST /credentials/probe for QueryTest relational jobs.</summary>
public sealed class BrokerQueryTestLeaseTests : IClassFixture<QueryTestLeaseFixture>
{
    private readonly QueryTestLeaseFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerQueryTestLeaseTests(QueryTestLeaseFixture fixture) => _f = fixture;

    /// <summary>Test helper: post.</summary>
    private async Task<HttpResponseMessage> PostAsync(string path, object body, Guid tenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    /// <summary>Test helper: probe job.</summary>
    private Task<HttpResponseMessage> ProbeJobAsync(Guid tenant, Guid jobId) => PostAsync("/credentials/probe", new { relationalJobId = jobId }, tenant);

    /// <summary>Test helper: audit.</summary>
    private static async Task<List<(string EventType, string? Reason, string? Purpose)>> AuditAsync(Guid jobId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode, JSON_VALUE(Attributes, '$.purpose') FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = @I ORDER BY Sequence;";
        command.Parameters.AddWithValue("@I", jobId.ToString("D"));
        var rows = new List<(string, string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>SE-B01(2): a QueryTest job row forged by SQL onto a DRAFT revision (even a submitted one) is denied with the single ProbeNotAvailable answer (the same text as an unknown job), nothing is leased and the denial is audited.</summary>
    [Fact]
    public async Task QueryTestJob_OnDraftRevision_DeniedProbeNotAvailable_NoLease_Audited()
    {
        var forged = await RelationalProbeData.SeedJobAsync(_f.Plain.TenantId, kind: "QueryTest", revisionStatus: "Draft", submitted: true);

        var response = await ProbeJobAsync(_f.Plain.TenantId, forged);
        var unknown = await ProbeJobAsync(_f.Plain.TenantId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var forgedProblem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        using var unknownProblem = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
        Assert.Equal(unknownProblem.RootElement.GetProperty("detail").GetString(), forgedProblem.RootElement.GetProperty("detail").GetString());
        Assert.Empty(await RelationalProbeData.LeasesAsync(forged));
        Assert.Contains(await AuditAsync(forged), a => a.EventType == "broker.probe.denied" && a.Reason == "ProbeNotAvailable");
    }

    /// <summary>SE-B02: a QueryTest job on an ACTIVE revision is leased (fixed probe TTL, own server) and the grant audit row carries purpose QueryTest; a Test job's grant row carries no purpose.</summary>
    [Fact]
    public async Task QueryTestJob_OnActiveRevision_Granted_AuditPurposeQueryTest()
    {
        var jobId = await RelationalProbeData.SeedJobAsync(_f.Plain.TenantId, kind: "QueryTest");

        var response = await ProbeJobAsync(_f.Plain.TenantId, jobId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("db1.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        var lease = Assert.Single(await RelationalProbeData.LeasesAsync(jobId));
        Assert.Equal(TimeSpan.FromSeconds(60), lease.ExpiresAt - lease.IssuedAt);
        var granted = Assert.Single(await AuditAsync(jobId), a => a.EventType == "broker.probe.granted");
        Assert.Equal("QueryTest", granted.Purpose);

        var testJob = await RelationalProbeData.SeedJobAsync(_f.Plain.TenantId, kind: "Test");
        Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(_f.Plain.TenantId, testJob)).StatusCode);
        Assert.Null(Assert.Single(await AuditAsync(testJob), a => a.EventType == "broker.probe.granted").Purpose);
    }

    /// <summary>
    /// SE-B03(2): with the query test cap at 3, the first three QueryTest leases are granted and the fourth is denied QueryTestCapExceeded (audited with purpose QueryTest, no lease). The burst is counted
    /// neither in the probe cap (2: a Test probe is still granted), nor in the tenant's run quota (3: a run lease is still granted).
    /// </summary>
    [Fact]
    public async Task QueryTestBurst_HitsOwnCap_ProbeCapAndRunQuotaUnaffected()
    {
        var tenant = _f.Capped.TenantId;
        for (var i = 0; i < QueryTestLeaseFixture.QueryTestCap; i++)
        {
            var job = await RelationalProbeData.SeedJobAsync(tenant, kind: "QueryTest");
            Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(tenant, job)).StatusCode);
        }

        var over = await RelationalProbeData.SeedJobAsync(tenant, kind: "QueryTest");
        var denied = await ProbeJobAsync(tenant, over);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Empty(await RelationalProbeData.LeasesAsync(over));
        var deniedRow = Assert.Single(await AuditAsync(over), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("QueryTestCapExceeded", "QueryTest"), (deniedRow.Reason, deniedRow.Purpose));

        // A Test probe is still granted (the probe cap is 2 and the three query test leases are not counted in it).
        var testJob = await RelationalProbeData.SeedJobAsync(tenant, kind: "Test");
        Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(tenant, testJob)).StatusCode);

        // A run lease is still granted (the run quota is 3 and the burst is not counted in it).
        var connectionJob = await RelationalProbeData.SeedJobAsync(tenant, status: "Completed");
        var connectionId = await RelationalProbeData.ActivateConnectionOfJobAsync(connectionJob);
        var runLease = await PostAsync("/credentials", new { runId = _f.Capped.RunId, targetType = "Relational", scopeName = "db-read", connectionId }, tenant);
        Assert.Equal(HttpStatusCode.OK, runLease.StatusCode);
    }

    /// <summary>SE-B03(2): the default query test cap is 100 and configuration can only lower it (a larger value is clamped to 100, a negative one to 0).</summary>
    [Fact]
    public void QueryTestCap_DefaultIs100_ConfigurationCanOnlyLowerIt()
    {
        Assert.Equal(100, new CredentialBrokerPolicyOptions().EffectiveQueryTestCap());
        Assert.Equal(100, new CredentialBrokerPolicyOptions { QueryTestMaxPerTenantPerHour = 5000 }.EffectiveQueryTestCap());
        Assert.Equal(7, new CredentialBrokerPolicyOptions { QueryTestMaxPerTenantPerHour = 7 }.EffectiveQueryTestCap());
        Assert.Equal(0, new CredentialBrokerPolicyOptions { QueryTestMaxPerTenantPerHour = -3 }.EffectiveQueryTestCap());
    }
}
