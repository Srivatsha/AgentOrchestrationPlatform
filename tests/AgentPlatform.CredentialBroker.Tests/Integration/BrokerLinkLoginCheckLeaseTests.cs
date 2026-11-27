// File: BrokerLinkLoginCheckLeaseTests.cs
// Host-level proofs of the LinkLoginCheck lease (build-project-connections-b, slice L2): the REAL Broker host (in process, over the real platform test database AGENTPLATFORM_TEST_DATABASE, a Development
// vault, link and job rows seeded straight into the connector tables). What is proved:
//   * a LinkLoginCheck job on the connection's ACTIVE revision for a PENDING link revision (a new link, not yet approved) is granted, and the pair the lease record (and so the vault) saw is the LINK
//     revision's pair, not the connection's own; the lease carries the Active revision's own server and port; the grant audit row carries purpose LinkLoginCheck and the linkId / linkRevisionId;
//   * the same for an Approved link revision;
//   * it is denied with the single ProbeNotAvailable answer (identical text to an unknown job), no lease, an audit row, for: a Draft connection revision, a link of ANOTHER connection, a Rejected,
//     Withdrawn or Superseded link revision, and a removed link;
//   * the kind has its own cap (LinkLoginCheckMaxPerTenantPerHour): the request past the cap is denied LinkLoginCheckCapExceeded and audited, while a Test probe and a run lease are unaffected.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.CredentialBroker.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

/// <summary>Hosts the Broker with a low link login check cap (3) and a vault holding the connection's own login and the link login.</summary>
public sealed class LinkLoginCheckLeaseFixture : IAsyncLifetime
{
    /// <summary>The link login check cap the host is configured with.</summary>
    public const int LinkCheckCap = 3;

    /// <summary>The link revision's scope name (a different pair from the connection's own db-read).</summary>
    public const string LinkScope = "link-login";

    /// <summary>The tenant used by the cap test (run quota 3).</summary>
    public SeededRun Capped { get; private set; } = default!;

    /// <summary>A second tenant for the grant and denial tests.</summary>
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
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/Relational/db-read", "{\"username\":\"own_login\",\"password\":\"" + RelationalProbeData.PasswordMarker + "\"}");
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/Relational/{LinkScope}", "{\"username\":\"link_login\",\"password\":\"" + RelationalProbeData.PasswordMarker + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:MaxTtl", "00:10:00");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            builder.UseSetting("CredentialBrokerPolicy:LinkLoginCheckMaxPerTenantPerHour", LinkCheckCap.ToString());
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

/// <summary>Host-level tests of POST /credentials/probe for LinkLoginCheck relational jobs.</summary>
public sealed class BrokerLinkLoginCheckLeaseTests : IClassFixture<LinkLoginCheckLeaseFixture>
{
    private readonly LinkLoginCheckLeaseFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerLinkLoginCheckLeaseTests(LinkLoginCheckLeaseFixture fixture) => _f = fixture;

    /// <summary>Test helper: post.</summary>
    private async Task<HttpResponseMessage> PostAsync(string path, object body, Guid tenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    /// <summary>Test helper: probe job.</summary>
    private Task<HttpResponseMessage> ProbeJobAsync(Guid tenant, Guid jobId) => PostAsync("/credentials/probe", new { relationalJobId = jobId }, tenant);

    /// <summary>Test helper: audit rows of a job (event type, reason, purpose, linkRevisionId).</summary>
    private static async Task<List<(string EventType, string? Reason, string? Purpose, string? LinkRevisionId)>> AuditAsync(Guid jobId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode, JSON_VALUE(Attributes, '$.purpose'), JSON_VALUE(Attributes, '$.linkRevisionId') FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = @I ORDER BY Sequence;";
        command.Parameters.AddWithValue("@I", jobId.ToString("D"));
        var rows = new List<(string, string?, string?, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        return rows;
    }

    /// <summary>Test helper: the connection and revision of a seeded job.</summary>
    private static async Task<(Guid ConnectionId, Guid RevisionId)> JobTargetAsync(Guid jobId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ConnectionId, RevisionId FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;";
        command.Parameters.AddWithValue("@J", jobId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetGuid(0), reader.GetGuid(1));
    }

    /// <summary>
    /// Test helper: seeds a connection (Active with its pointer and a carried-over NULL-project link, or a Draft), a link in a NEW project with one revision carrying the link pair in the given status,
    /// and a Running LinkLoginCheck job on the connection's revision for that link revision.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="draftConnection">True for a Draft connection revision.</param>
    /// <param name="linkStatus">Pending, Approved, Rejected, Withdrawn or Superseded.</param>
    /// <param name="removeLink">True to remove the link after seeding.</param>
    /// <returns>The job id and the link revision id.</returns>
    private static async Task<(Guid JobId, Guid LinkRevisionId)> SeedAsync(Guid tenant, bool draftConnection = false, string linkStatus = "Pending", bool removeLink = false)
    {
        var seed = await RelationalProbeData.SeedJobAsync(tenant, status: "Completed", kind: "Test", revisionStatus: draftConnection ? "Draft" : "Active");
        var (connectionId, revisionId) = await JobTargetAsync(seed);
        if (!draftConnection)
        {
            await RelationalProbeData.ActivateConnectionOfJobAsync(seed);
        }

        var project = await LinkTestData.SeedProjectAsync(tenant);
        var link = await LinkTestData.SeedLinkAsync(tenant, connectionId, project, "Relational", LinkLoginCheckLeaseFixture.LinkScope, approved: linkStatus is "Approved" or "Superseded");
        if (linkStatus == "Superseded")
        {
            // Approved -> Superseded (the legal path: the state machine does not allow Pending -> Superseded).
            await LinkTestData.ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = NULL WHERE LinkId = @L;", ("@L", link.LinkId));
            await LinkTestData.ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", link.RevisionId));
        }
        else if (linkStatus is "Rejected" or "Withdrawn")
        {
            var decider = await LinkTestData.NewUserAsync();
            await LinkTestData.ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = @S, DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@S", linkStatus), ("@U", decider), ("@R", link.RevisionId));
        }

        if (removeLink)
        {
            await LinkTestData.RemoveLinkAsync(link.LinkId);
        }

        var jobId = await InsertRunningJobAsync(tenant, connectionId, revisionId, link.RevisionId);
        return (jobId, link.RevisionId);
    }

    /// <summary>Test helper: inserts a LinkLoginCheck job (as the Platform API does) and claims it (as the Runner does).</summary>
    private static async Task<Guid> InsertRunningJobAsync(Guid tenant, Guid connectionId, Guid revisionId, Guid linkRevisionId)
    {
        var jobId = Guid.NewGuid();
        var requester = await LinkTestData.NewUserAsync();
        await LinkTestData.ExecAsync(
            "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId) VALUES (@J, @T, @C, @R, @U, N'LinkLoginCheck', @L);",
            ("@J", jobId), ("@T", tenant), ("@C", connectionId), ("@R", revisionId), ("@U", requester), ("@L", linkRevisionId));
        await LinkTestData.ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'probe-test' WHERE JobId = @J;", ("@J", jobId));
        return jobId;
    }

    /// <summary>A Pending link revision of a NEW link (not yet approved) is checkable: the lease is granted for the Active revision's own server and port, the pair leased is the LINK revision's, and the grant is audited with purpose and link ids.</summary>
    [Theory]
    [InlineData("Pending")]
    [InlineData("Approved")]
    public async Task LinkLoginCheck_OnActiveRevision_Granted_WithTheLinkPair(string linkStatus)
    {
        var (jobId, linkRevisionId) = await SeedAsync(_f.Plain.TenantId, linkStatus: linkStatus);

        var response = await ProbeJobAsync(_f.Plain.TenantId, jobId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("db1.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(1433, body.RootElement.GetProperty("approvedPort").GetInt32());
        var lease = Assert.Single(await RelationalProbeData.LeasesAsync(jobId));
        Assert.Equal(("Relational", LinkLoginCheckLeaseFixture.LinkScope), (lease.TargetType, lease.ScopeName));
        Assert.Equal(TimeSpan.FromSeconds(60), lease.ExpiresAt - lease.IssuedAt);
        var granted = Assert.Single(await AuditAsync(jobId), a => a.EventType == "broker.probe.granted");
        Assert.Equal("LinkLoginCheck", granted.Purpose);
        Assert.Equal(linkRevisionId.ToString("D"), granted.LinkRevisionId, ignoreCase: true);
    }

    /// <summary>Every ineligible case is the single ProbeNotAvailable answer (the same detail as an unknown job), no lease is issued and the denial is audited.</summary>
    [Theory]
    [InlineData("DraftConnection")]
    [InlineData("Rejected")]
    [InlineData("Withdrawn")]
    [InlineData("Superseded")]
    [InlineData("RemovedLink")]
    public async Task LinkLoginCheck_Ineligible_DeniedProbeNotAvailable_NoLease_Audited(string scenario)
    {
        var (jobId, _) = scenario switch
        {
            "DraftConnection" => await SeedAsync(_f.Plain.TenantId, draftConnection: true),
            "RemovedLink" => await SeedAsync(_f.Plain.TenantId, removeLink: true),
            _ => await SeedAsync(_f.Plain.TenantId, linkStatus: scenario),
        };

        var response = await ProbeJobAsync(_f.Plain.TenantId, jobId);
        var unknown = await ProbeJobAsync(_f.Plain.TenantId, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        using var unknownProblem = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
        Assert.Equal(unknownProblem.RootElement.GetProperty("detail").GetString(), problem.RootElement.GetProperty("detail").GetString());
        Assert.Empty(await RelationalProbeData.LeasesAsync(jobId));
        Assert.Contains(await AuditAsync(jobId), a => a.EventType == "broker.probe.denied" && a.Reason == "ProbeNotAvailable");
    }

    /// <summary>A job whose link revision belongs to a link of ANOTHER connection can never be inserted (trigger 50554), so the Broker never sees one; and if the Active pointer is not the job's revision (a revision since superseded) the lease is denied.</summary>
    [Fact]
    public async Task LinkOfAnotherConnection_CannotBeInserted_AndASupersededConnectionRevisionIsDenied()
    {
        var tenant = _f.Plain.TenantId;
        var seedA = await RelationalProbeData.SeedJobAsync(tenant, status: "Completed", kind: "Test");
        var (connectionA, revisionA) = await JobTargetAsync(seedA);
        await RelationalProbeData.ActivateConnectionOfJobAsync(seedA);
        var seedB = await RelationalProbeData.SeedJobAsync(tenant, status: "Completed", kind: "Test");
        var (connectionB, _) = await JobTargetAsync(seedB);
        var linkOfB = await LinkTestData.SeedLinkAsync(tenant, connectionB, await LinkTestData.SeedProjectAsync(tenant), "Relational", LinkLoginCheckLeaseFixture.LinkScope, approved: false);

        var forged = await Assert.ThrowsAnyAsync<Microsoft.Data.SqlClient.SqlException>(() => InsertRunningJobAsync(tenant, connectionA, revisionA, linkOfB.RevisionId));
        Assert.Equal(50554, forged.Number);

        // The connection's Active pointer moves on: a job on the old revision (inserted before the move) is denied.
        var project = await LinkTestData.SeedProjectAsync(tenant);
        var link = await LinkTestData.SeedLinkAsync(tenant, connectionA, project, "Relational", LinkLoginCheckLeaseFixture.LinkScope, approved: false);
        var staleJob = await InsertRunningJobAsync(tenant, connectionA, revisionA, link.RevisionId);
        await LinkTestData.ReplaceConnectionLoginAsync(connectionA, "db-read-2");

        var response = await ProbeJobAsync(tenant, staleJob);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await RelationalProbeData.LeasesAsync(staleJob));
        Assert.Contains(await AuditAsync(staleJob), a => a.EventType == "broker.probe.denied" && a.Reason == "ProbeNotAvailable");
    }

    /// <summary>The own cap (3): the first three are granted and the fourth is denied LinkLoginCheckCapExceeded (audited with purpose LinkLoginCheck, no lease); a Test probe and a run lease are still granted.</summary>
    [Fact]
    public async Task LinkLoginCheckBurst_HitsOwnCap_ProbeCapAndRunQuotaUnaffected()
    {
        var tenant = _f.Capped.TenantId;
        for (var i = 0; i < LinkLoginCheckLeaseFixture.LinkCheckCap; i++)
        {
            var (job, _) = await SeedAsync(tenant);
            Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(tenant, job)).StatusCode);
        }

        var (over, _) = await SeedAsync(tenant);
        var denied = await ProbeJobAsync(tenant, over);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Empty(await RelationalProbeData.LeasesAsync(over));
        var deniedRow = Assert.Single(await AuditAsync(over), a => a.EventType == "broker.probe.denied");
        Assert.Equal(("LinkLoginCheckCapExceeded", "LinkLoginCheck"), (deniedRow.Reason, deniedRow.Purpose));

        var testJob = await RelationalProbeData.SeedJobAsync(tenant, kind: "Test");
        Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(tenant, testJob)).StatusCode);

        var connectionJob = await RelationalProbeData.SeedJobAsync(tenant, status: "Completed");
        var connectionId = await RelationalProbeData.ActivateConnectionOfJobAsync(connectionJob);
        var runLease = await PostAsync("/credentials", new { runId = _f.Capped.RunId, targetType = "Relational", scopeName = "db-read", connectionId }, tenant);
        Assert.Equal(HttpStatusCode.OK, runLease.StatusCode);
    }
}
