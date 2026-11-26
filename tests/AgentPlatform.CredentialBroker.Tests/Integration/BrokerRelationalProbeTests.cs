// File: BrokerRelationalProbeTests.cs
// Host-level proofs of the run-less PROBE lease for relational Test and Introspection jobs (build-connection-wizard part B, threat model connection-wizard.md 5.6.2, control W31): the REAL Broker
// host over the real platform test database (AGENTPLATFORM_TEST_DATABASE), a Development vault holding a { username, password } secret per tenant, and job rows seeded straight into
// connectors.RelationalIntrospectionJobs with their revision and details. What is proved: a Running job of the token's tenant is leased the credential with the fixed probe TTL; one open lease
// per job (a filtered unique index backs it); an unknown, foreign, unclaimed or finished job gets ONE identical denial; a Draft revision is leased only after submission, for its own server, and
// only when that server is one of the scope's bound destinations (or the scope has none; QA-D03: another server is ScopeBoundElsewhere); both ids, neither id and an empty id are a 400; the
// grant is audited with the relationalJobId attribute and no secret value reaches any audit column or attribute. WB-F01(b): the lease response carries the normalised server and port the
// decision was made on.
// QA-B09: two concurrent requests for one job produce exactly one lease (the filtered unique index and the outstanding check back it).

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialBroker.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

/// <summary>Seeds relational jobs (definition, connection, revision, details, job row) straight into the connector tables.</summary>
public static class RelationalProbeData
{
    /// <summary>The scope every seeded relational revision points at.</summary>
    public static readonly CredentialScope Scope = new("Relational", "db-read");

    /// <summary>A marker in the vault value; it must appear in no audit column or attribute.</summary>
    public const string PasswordMarker = "rel-pass-MARKER-90210";

    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CheckerUserId = Guid.Parse("22222222-2222-2222-2222-222222222301");

    /// <summary>Seeds one relational job.</summary>
    /// <param name="tenantId">The tenant that owns the connection.</param>
    /// <param name="status">Pending, Running (the default) or Completed.</param>
    /// <param name="kind">Test or Introspection.</param>
    /// <param name="revisionStatus">Active (the default) or Draft.</param>
    /// <param name="server">The details' server.</param>
    /// <param name="port">The details' port.</param>
    /// <param name="withDetails">False seeds a revision with no details row.</param>
    /// <returns>The job id.</returns>
    public static async Task<Guid> SeedJobAsync(Guid tenantId, string status = "Running", string kind = "Test", string revisionStatus = "Active", string server = "db1.example.test", int port = 1433, bool withDetails = true, bool submitted = true)
    {
        var definitionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, "IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @TT AND ScopeName = @S) INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (@TT, @S);", ("@TT", Scope.TargetType), ("@S", Scope.ScopeName));
        await Exec(connection, "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Relational', N'SqlServer', N'Rel', N'database', @U);",
            ("@D", definitionId), ("@T", tenantId), ("@K", "r" + definitionId.ToString("N")[..12]), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", tenantId), ("@D", definitionId), ("@N", "rel-" + connectionId.ToString("N")), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'relational:details', @TT, @S, 1000, @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", tenantId), ("@TT", Scope.TargetType), ("@S", Scope.ScopeName), ("@A", DevUserId));
        if (withDetails)
        {
            await Exec(connection, "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, @S, @P, N'Lab', N'Mandatory');",
                ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@S", server), ("@P", port));
        }

        if (revisionStatus == "Active")
        {
            await Exec(connection, "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @C, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", revisionId), ("@C", CheckerUserId));
        }

        if (revisionStatus == "Draft" && submitted)
        {
            await Exec(connection, "INSERT INTO connectors.ConnectionSubmissions (TenantId, ConnectionId, RevisionId, ManifestSha256, RevisionSha256, SubmittedBy) VALUES (@T, @C, @R, REPLICATE('a', 64), REPLICATE('b', 64), @U);",
                ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@U", DevUserId));
        }

        await Exec(connection, "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind) VALUES (@J, @T, @C, @R, @U, @K);",
            ("@J", jobId), ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@U", DevUserId), ("@K", kind));
        if (status is "Running" or "Completed")
        {
            await Exec(connection, "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'probe-test' WHERE JobId = @J;", ("@J", jobId));
        }

        if (status == "Completed")
        {
            await Exec(connection, "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK' WHERE JobId = @J;", ("@J", jobId));
        }

        return jobId;
    }

    /// <summary>Points the connection of a seeded job at the job's Active revision (the run lease reads Connections.ActiveRevisionId).</summary>
    /// <param name="jobId">A seeded job whose revision is Active.</param>
    /// <returns>The connection id.</returns>
    public static async Task<Guid> ActivateConnectionOfJobAsync(Guid jobId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"UPDATE c SET ActiveRevisionId = j.RevisionId FROM connectors.Connections c JOIN connectors.RelationalIntrospectionJobs j ON j.ConnectionId = c.ConnectionId WHERE j.JobId = @I;
SELECT ConnectionId FROM connectors.RelationalIntrospectionJobs WHERE JobId = @I;";
        command.Parameters.AddWithValue("@I", jobId);
        var connectionId = (Guid)(await command.ExecuteScalarAsync())!;

        // build-project-connections D4: a run lease for a connection needs an approved link; these runs are outside a project, so the NULL-project link carries the connection's own Active pair.
        await LinkTestData.LinkActiveConnectionAsync(connectionId, null);
        return connectionId;
    }

    /// <summary>Reads the lease rows of a job (newest last).</summary>
    /// <param name="jobId">The job.</param>
    /// <returns>Rows of (LeaseId, TenantId, TargetType, ScopeName, IssuedAt, ExpiresAt, RevokedAt).</returns>
    public static async Task<List<(Guid LeaseId, Guid TenantId, string TargetType, string ScopeName, DateTime IssuedAt, DateTime ExpiresAt, DateTime? RevokedAt)>> LeasesAsync(Guid jobId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT LeaseId, TenantId, TargetType, ScopeName, IssuedAt, ExpiresAt, RevokedAt FROM security.CredentialLeases WHERE RelationalJobId = @I ORDER BY IssuedAt;";
        command.Parameters.AddWithValue("@I", jobId);
        var rows = new List<(Guid, Guid, string, string, DateTime, DateTime, DateTime?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetDateTime(4), reader.GetDateTime(5), reader.IsDBNull(6) ? null : reader.GetDateTime(6)));
        }

        return rows;
    }

    private static async Task Exec(SqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>Hosts the Broker with a Development vault holding a relational login for four tenants.</summary>
public sealed class RelationalProbeFixture : IAsyncLifetime
{
    /// <summary>Tenant A: quota 500, ACTIVE revisions only (db1.example.test:1433 and other.example.test:1433), so its scope is bound to those destinations (SE-D01).</summary>
    public SeededRun TenantA { get; private set; } = default!;

    /// <summary>A tenant with Active and Draft revisions, all at db1.example.test:1433 (the same destination, so a submitted Draft is never ScopeBoundElsewhere).</summary>
    public SeededRun Mixed { get; private set; } = default!;

    /// <summary>Tenant B: another tenant with the same scope name.</summary>
    public SeededRun TenantB { get; private set; } = default!;

    /// <summary>A tenant with DRAFT revisions only: it must never get an Active revision (nor an earlier open submission at another server), or its fresh-scope Draft grant would become ScopeBoundElsewhere.</summary>
    public SeededRun Drafts { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        TenantA = await BrokerTestData.SeedRunAsync(500, "Running");
        TenantB = await BrokerTestData.SeedRunAsync(500, "Running");
        Drafts = await BrokerTestData.SeedRunAsync(500, "Running");
        Mixed = await BrokerTestData.SeedRunAsync(500, "Running");
        await HostBindingData.EnsureCatalogScopeAsync(RelationalProbeData.Scope);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { TenantA, TenantB, Drafts, Mixed })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/Relational/db-read", "{\"username\":\"wiz_probe\",\"password\":\"" + RelationalProbeData.PasswordMarker + "\"}");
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

/// <summary>Host-level tests of POST /credentials/probe for relational jobs.</summary>
public sealed class BrokerRelationalProbeTests : IClassFixture<RelationalProbeFixture>
{
    private readonly RelationalProbeFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerRelationalProbeTests(RelationalProbeFixture fixture) => _f = fixture;

    private static string Token(Guid tenant) => ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = "agent-runner" });

    private async Task<HttpResponseMessage> PostAsync(string path, object body, Guid tenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(tenant));
        return await _f.Client.SendAsync(request);
    }

    private Task<HttpResponseMessage> ProbeJobAsync(Guid tenant, Guid jobId) => PostAsync("/credentials/probe", new { relationalJobId = jobId }, tenant);

    private static async Task<List<(string EventType, string? Reason)>> AuditAsync(Guid jobId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, ReasonCode FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = @I ORDER BY Sequence;";
        command.Parameters.AddWithValue("@I", jobId.ToString("D"));
        var rows = new List<(string, string?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    /// <summary>W31: a Running job of the token's tenant is leased the { username, password } with the fixed 60 s probe TTL; the lease row names the job and no run; the grant is audited with relationalJobId and no secret.</summary>
    [Fact]
    public async Task RelationalJob_Granted_TtlProbeMax()
    {
        var jobId = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId);

        var response = await ProbeJobAsync(_f.TenantA.TenantId, jobId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var secret = body.RootElement.GetProperty("secret");
        Assert.Equal(new[] { "password", "username" }, secret.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());
        Assert.Equal("Relational", body.RootElement.GetProperty("targetType").GetString());
        Assert.Equal(jobId, body.RootElement.GetProperty("relationalJobId").GetGuid());
        Assert.Equal("db1.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(1433, body.RootElement.GetProperty("approvedPort").GetInt32());
        var lease = Assert.Single(await RelationalProbeData.LeasesAsync(jobId));
        Assert.Equal(TimeSpan.FromSeconds(60), lease.ExpiresAt - lease.IssuedAt);
        Assert.Null(lease.RevokedAt);
        var audit = await AuditAsync(jobId);
        Assert.Contains(audit, a => a.EventType == "broker.probe.granted");
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = @I AND (CONVERT(nvarchar(max), Attributes) LIKE '%' + @M + '%' OR ISNULL(ReasonCode, N'') LIKE '%' + @M + '%');";
        command.Parameters.AddWithValue("@I", jobId.ToString("D"));
        command.Parameters.AddWithValue("@M", RelationalProbeData.PasswordMarker);
        Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);

        // Revoking closes the lease.
        var revoke = await PostAsync("/credentials/revoke", new { leaseId = lease.LeaseId }, _f.TenantA.TenantId);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.NotNull(Assert.Single(await RelationalProbeData.LeasesAsync(jobId)).RevokedAt);
    }

    /// <summary>W31: an introspection job is leased the same way (the job kind does not change the lease).</summary>
    [Fact]
    public async Task RelationalIntrospectionJob_Granted()
    {
        var jobId = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId, kind: "Introspection");

        Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(_f.TenantA.TenantId, jobId)).StatusCode);
    }

    /// <summary>W31: one unrevoked lease per job: a second request is refused (409-class denial, 403 with the fixed text), and after the revoke a re-request is possible.</summary>
    [Fact]
    public async Task RelationalJob_OneOpenLease()
    {
        var jobId = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId);
        var first = await ProbeJobAsync(_f.TenantA.TenantId, jobId);
        using var body = JsonDocument.Parse(await first.Content.ReadAsStringAsync());

        var second = await ProbeJobAsync(_f.TenantA.TenantId, jobId);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        Assert.Single(await RelationalProbeData.LeasesAsync(jobId));
        await PostAsync("/credentials/revoke", new { leaseId = body.RootElement.GetProperty("leaseId").GetGuid() }, _f.TenantA.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(_f.TenantA.TenantId, jobId)).StatusCode);
    }

    /// <summary>QA-B09: eight requests for the same job released together (gated start) produce exactly ONE lease and seven denials; the database holds one unrevoked lease row.</summary>
    [Fact]
    public async Task RelationalJob_ConcurrentRequests_OneOpenLease()
    {
        var jobId = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId);
        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(0, 8).Select(async _ =>
        {
            await gate.Task;
            return (await ProbeJobAsync(_f.TenantA.TenantId, jobId)).StatusCode;
        }).ToList();

        gate.SetResult();
        var codes = await Task.WhenAll(calls);

        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.OK));
        Assert.True(codes.Count(c => c == HttpStatusCode.Forbidden) == 7, string.Join(",", codes));
        Assert.Single(await RelationalProbeData.LeasesAsync(jobId));
    }

    /// <summary>W31: an unknown job, another tenant's job, an unclaimed job and a finished job get ONE identical denial, so no oracle exists for another tenant's ids.</summary>
    [Fact]
    public async Task RelationalJob_ForeignOrUnknown_DeniedIdentically()
    {
        var foreign = await RelationalProbeData.SeedJobAsync(_f.TenantB.TenantId);
        var pending = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId, status: "Pending");
        var finished = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId, status: "Completed");
        var noDetails = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId, withDetails: false);

        var texts = new List<string>();
        foreach (var id in new[] { Guid.NewGuid(), foreign, pending, finished, noDetails })
        {
            var response = await ProbeJobAsync(_f.TenantA.TenantId, id);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            texts.Add(problem.RootElement.GetProperty("detail").GetString()!);
        }

        Assert.Single(texts.Distinct());
        Assert.Empty(await RelationalProbeData.LeasesAsync(foreign));
    }

    /// <summary>D1 (replaces W31's list rule): a Draft relational revision is leased for its own server and port only after submission; an unsubmitted Draft is HostNotAllowed (NotSubmitted) and nothing is issued.</summary>
    [Fact]
    public async Task RelationalJob_DraftNeedsSubmission()
    {
        var submitted = await RelationalProbeData.SeedJobAsync(_f.Drafts.TenantId, revisionStatus: "Draft", server: "db1.example.test");
        var unsubmitted = await RelationalProbeData.SeedJobAsync(_f.Drafts.TenantId, revisionStatus: "Draft", server: "other.example.test", submitted: false);

        Assert.Equal(HttpStatusCode.OK, (await ProbeJobAsync(_f.Drafts.TenantId, submitted)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProbeJobAsync(_f.Drafts.TenantId, unsubmitted)).StatusCode);
        Assert.Empty(await RelationalProbeData.LeasesAsync(unsubmitted));
        Assert.Contains(await AuditAsync(unsubmitted), a => a.EventType == "broker.probe.denied" && a.Reason == "HostNotAllowed");
    }

    /// <summary>
    /// A Test or Discover job is leased for its revision's own server and port: an ACTIVE revision always (no list to be on), a DRAFT only after submission; an unsubmitted Draft is denied
    /// HostNotAllowed with the audit policy NotSubmitted. Nothing is leased for a denial.
    /// </summary>
    /// <param name="kind">Test or Introspection.</param>
    /// <param name="revisionStatus">Active or Draft.</param>
    /// <param name="submitted">Whether the Draft was submitted.</param>
    /// <param name="expectedStatus">The HTTP status.</param>
    /// <param name="expectedPolicy">The audit policy of a denial, or null for a grant.</param>
    [Theory]
    [InlineData("Test", "Active", true, HttpStatusCode.OK, null)]
    [InlineData("Introspection", "Active", true, HttpStatusCode.OK, null)]
    [InlineData("Test", "Draft", false, HttpStatusCode.Forbidden, "NotSubmitted")]
    [InlineData("Introspection", "Draft", false, HttpStatusCode.Forbidden, "NotSubmitted")]
    [InlineData("Test", "Draft", true, HttpStatusCode.OK, null)]
    public async Task RelationalJob_BoundToItsOwnDestination(string kind, string revisionStatus, bool submitted, HttpStatusCode expectedStatus, string? expectedPolicy)
    {
        var jobId = await RelationalProbeData.SeedJobAsync(_f.Mixed.TenantId, kind: kind, revisionStatus: revisionStatus, submitted: submitted);

        var response = await ProbeJobAsync(_f.Mixed.TenantId, jobId);

        Assert.Equal(expectedStatus, response.StatusCode);
        if (expectedPolicy is null)
        {
            Assert.Single(await RelationalProbeData.LeasesAsync(jobId));
            return;
        }

        Assert.Empty(await RelationalProbeData.LeasesAsync(jobId));
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ReasonCode, JSON_VALUE(Attributes, '$.hostPolicy') FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = @I AND EventType = N'broker.probe.denied';";
        command.Parameters.AddWithValue("@I", jobId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(("HostNotAllowed", expectedPolicy), (reader.GetString(0), reader.GetString(1)));
    }

    /// <summary>An Active relational revision is leased for its own server whatever it is (the destination is the revision row's; there is no list to be on), and the lease names that server.</summary>
    [Fact]
    public async Task RelationalJob_ActiveRevision_GrantedForItsOwnServer()
    {
        var own = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId, server: "other.example.test");

        var response = await ProbeJobAsync(_f.TenantA.TenantId, own);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("other.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(1433, body.RootElement.GetProperty("approvedPort").GetInt32());
    }

    /// <summary>QA-D03: a submitted Draft relational revision pointed at ANOTHER server while an Active connection (Connections.ActiveRevisionId set) binds the scope to db1.example.test is refused: 403, no lease, audit hostPolicy ScopeBoundElsewhere.</summary>
    [Fact]
    public async Task RelationalJob_SubmittedDraft_OtherServer_ScopeBoundElsewhere()
    {
        var active = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId, server: "db1.example.test");
        await RelationalProbeData.ActivateConnectionOfJobAsync(active);
        var jobId = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId, revisionStatus: "Draft", server: "db2.attacker.example.test");

        var response = await ProbeJobAsync(_f.TenantA.TenantId, jobId);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await RelationalProbeData.LeasesAsync(jobId));
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ReasonCode, JSON_VALUE(Attributes, '$.hostPolicy') FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.relationalJobId') = @I AND EventType = N'broker.probe.denied';";
        command.Parameters.AddWithValue("@I", jobId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(("HostNotAllowed", "ScopeBoundElsewhere"), (reader.GetString(0), reader.GetString(1)));
    }

    /// <summary>W31: both ids, neither id and an all-zero id are a 400, and the refusal is audited.</summary>
    [Fact]
    public async Task BothIdsOrNeither_400()
    {
        var jobId = await RelationalProbeData.SeedJobAsync(_f.TenantA.TenantId);

        var both = await PostAsync("/credentials/probe", new { connectionTestId = Guid.NewGuid(), relationalJobId = jobId }, _f.TenantA.TenantId);
        var neither = await PostAsync("/credentials/probe", new { }, _f.TenantA.TenantId);
        var empty = await PostAsync("/credentials/probe", new { relationalJobId = Guid.Empty }, _f.TenantA.TenantId);

        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, neither.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Empty(await RelationalProbeData.LeasesAsync(jobId));
        Assert.Contains(await AuditAsync(jobId), a => a.EventType == "broker.probe.denied" && a.Reason == "InvalidRequest");
    }
}
