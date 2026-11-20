// File: BrokerIntakeLeaseTests.cs
// Host-level proofs of the run-less lease of an email intake cycle (build-email-intake, threat model docs/architecture/threat-models/email-intake.md 5.3, control EI-C05):
// the REAL Broker host over the platform test database (AGENTPLATFORM_TEST_DATABASE), a Development vault holding { username, password } per tenant, and intake rows
// seeded straight into intake.Intakes / intake.IntakeCycles with a Mailbox connection, its ACTIVE revision and mailbox details. What is proved: a listed host is granted
// with the cycle TTL (clamped to 10 minutes); an UNBOUND scope is refused (a new capability: no legacy allow); an unlisted host is refused; an unknown, foreign, stale
// or finished cycle, or a cycle of a stopped intake, gets ONE identical denial; one open lease per cycle; two ids or none are a 400; no secret reaches the audit.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialBroker.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

/// <summary>Seeds intake cycles with their intake, connection, Active revision and details.</summary>
public static class IntakeLeaseData
{
    /// <summary>The scope every seeded mailbox revision points at.</summary>
    public static readonly CredentialScope Scope = new("Mailbox", "mailbox-intake");

    /// <summary>A marker in the vault value; it must appear in no audit column or attribute.</summary>
    public const string PasswordMarker = "mbx-pass-MARKER-44120";

    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CheckerUserId = Guid.Parse("22222222-2222-2222-2222-222222222301");

    /// <summary>Seeds one intake cycle.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="server">The IMAP server of the details.</param>
    /// <param name="cycleStatus">Running (default) or Completed.</param>
    /// <param name="intakeStatus">Running (default), Stopped or Paused.</param>
    /// <param name="ageMinutes">How old the cycle row is.</param>
    /// <returns>The cycle id.</returns>
    public static async Task<Guid> SeedCycleAsync(Guid tenantId, string server = "imap.example.test", string cycleStatus = "Running", string intakeStatus = "Running", int ageMinutes = 0)
    {
        var definitionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var queueId = Guid.NewGuid();
        var intakeId = Guid.NewGuid();
        var cycleId = Guid.NewGuid();
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, "IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @TT AND ScopeName = @S) INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (@TT, @S);", ("@TT", Scope.TargetType), ("@S", Scope.ScopeName));
        await Exec(connection, "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Mailbox', N'imap', N'Mailbox', N'mailbox', @U);",
            ("@D", definitionId), ("@T", tenantId), ("@K", "m" + definitionId.ToString("N")[..12]), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", tenantId), ("@D", definitionId), ("@N", "mbx-" + connectionId.ToString("N")), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'imaps://mailbox', @TT, @S, @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", tenantId), ("@TT", Scope.TargetType), ("@S", Scope.ScopeName), ("@A", DevUserId));
        await Exec(connection, "INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R, N'imap', @S, 993, N'implicitTls');",
            ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@S", server));
        await Exec(connection, "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @C, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @Conn;",
            ("@R", revisionId), ("@C", CheckerUserId), ("@Conn", connectionId));
        await Exec(connection, "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U); INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, @QN);",
            ("@P", projectId), ("@T", tenantId), ("@N", "intake-" + projectId.ToString("N")), ("@U", DevUserId), ("@Q", queueId), ("@QN", "q-" + queueId.ToString("N")));
        await Exec(connection, @"INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, PausedReason, Folder, ProcessedAction, TargetKind, TargetQueueId, CreatedBy)
VALUES (@I, @T, @P, @C, @N, @St, CASE WHEN @St = N'Paused' THEN N'TEST' END, N'INBOX', N'Keyword', N'Queue', @Q, @U);",
            ("@I", intakeId), ("@T", tenantId), ("@P", projectId), ("@C", connectionId), ("@N", "intake-" + intakeId.ToString("N")), ("@St", intakeStatus), ("@Q", queueId), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO intake.IntakeCycles (IntakeCycleId, TenantId, IntakeId, Status, StartedAt, CompletedAt, ResultCode) VALUES (@Y, @T, @I, @S, DATEADD(MINUTE, -@Age, SYSUTCDATETIME()), CASE WHEN @S = N'Completed' THEN SYSUTCDATETIME() END, CASE WHEN @S = N'Completed' THEN N'OK' END);",
            ("@Y", cycleId), ("@T", tenantId), ("@I", intakeId), ("@S", cycleStatus), ("@Age", ageMinutes));
        return cycleId;
    }

    /// <summary>Reads the lease rows of a cycle.</summary>
    /// <param name="cycleId">The cycle.</param>
    /// <returns>Rows of (LeaseId, IssuedAt, ExpiresAt, RevokedAt).</returns>
    public static async Task<List<(Guid LeaseId, DateTime IssuedAt, DateTime ExpiresAt, DateTime? RevokedAt)>> LeasesAsync(Guid cycleId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT LeaseId, IssuedAt, ExpiresAt, RevokedAt FROM security.CredentialLeases WHERE IntakeCycleId = @I ORDER BY IssuedAt;";
        command.Parameters.AddWithValue("@I", cycleId);
        var rows = new List<(Guid, DateTime, DateTime, DateTime?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetGuid(0), reader.GetDateTime(1), reader.GetDateTime(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3)));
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

/// <summary>Hosts the Broker with a Development vault holding a mailbox login for three tenants; the intake cycle TTL is configured at 30 minutes to prove the clamp.</summary>
public sealed class IntakeLeaseFixture : IAsyncLifetime
{
    /// <summary>A tenant whose scope is bound with imap.example.test:993 listed.</summary>
    public SeededRun Listed { get; private set; } = default!;

    /// <summary>A tenant whose scope is NOT bound.</summary>
    public SeededRun Unbound { get; private set; } = default!;

    /// <summary>Another tenant (bound) for the foreign-id case.</summary>
    public SeededRun Other { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Listed = await BrokerTestData.SeedRunAsync(500, "Running");
        Unbound = await BrokerTestData.SeedRunAsync(500, "Running");
        Other = await BrokerTestData.SeedRunAsync(500, "Running");
        await HostBindingData.BindAsync(Listed.TenantId, IntakeLeaseData.Scope, "imap.example.test", 993);
        await HostBindingData.BindAsync(Other.TenantId, IntakeLeaseData.Scope, "imap.example.test", 993);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Listed, Unbound, Other })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/Mailbox/mailbox-intake", "{\"username\":\"ap@example.test\",\"password\":\"" + IntakeLeaseData.PasswordMarker + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:MaxTtl", "01:00:00");
            builder.UseSetting("CredentialBrokerPolicy:IntakeCycleTtl", "00:30:00");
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

/// <summary>EI-C05: host-level tests of POST /credentials/probe for intake cycles.</summary>
public sealed class BrokerIntakeLeaseTests : IClassFixture<IntakeLeaseFixture>
{
    private readonly IntakeLeaseFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host.</param>
    public BrokerIntakeLeaseTests(IntakeLeaseFixture fixture) => _f = fixture;

    private static string Token(Guid tenant) => ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = "agent-runner" });

    private async Task<HttpResponseMessage> PostAsync(string path, object body, Guid tenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(tenant));
        return await _f.Client.SendAsync(request);
    }

    private Task<HttpResponseMessage> ProbeAsync(Guid tenant, Guid cycleId) => PostAsync("/credentials/probe", new { intakeCycleId = cycleId }, tenant);

    /// <summary>EI-C05: a listed host is granted; the lease names the cycle and no run; no secret reaches the audit; revoke closes it.</summary>
    [Fact]
    public async Task ListedHost_Granted()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId);
        var response = await ProbeAsync(_f.Listed.TenantId, cycle);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Mailbox", body.RootElement.GetProperty("targetType").GetString());
        var lease = Assert.Single(await IntakeLeaseData.LeasesAsync(cycle));
        await using (var connection = await BrokerTestData.OpenAsync())
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.intakeCycleId') = @I AND (CONVERT(nvarchar(max), Attributes) LIKE '%' + @M + '%' OR ISNULL(ReasonCode, N'') LIKE '%' + @M + '%');";
            command.Parameters.AddWithValue("@I", cycle.ToString("D"));
            command.Parameters.AddWithValue("@M", IntakeLeaseData.PasswordMarker);
            Assert.Equal(0, (int)(await command.ExecuteScalarAsync())!);
            command.CommandText = "SELECT COUNT(*) FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.intakeCycleId') = @I AND EventType = N'broker.probe.granted';";
            Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
        }

        var revoke = await PostAsync("/credentials/revoke", new { leaseId = lease.LeaseId }, _f.Listed.TenantId);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.NotNull(Assert.Single(await IntakeLeaseData.LeasesAsync(cycle)).RevokedAt);
    }

    /// <summary>EI-C05: an UNBOUND scope is refused even for an Active revision (no legacy allow for the new MailboxIntake purpose).</summary>
    [Fact]
    public async Task UnboundScope_Denied()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Unbound.TenantId);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProbeAsync(_f.Unbound.TenantId, cycle)).StatusCode);
        Assert.Empty(await IntakeLeaseData.LeasesAsync(cycle));
    }

    /// <summary>EI-C05: a server that the bound scope does not list is refused.</summary>
    [Fact]
    public async Task UnlistedHost_Denied()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId, server: "attacker.example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await ProbeAsync(_f.Listed.TenantId, cycle)).StatusCode);
        Assert.Empty(await IntakeLeaseData.LeasesAsync(cycle));
    }

    /// <summary>EI-C05: unknown, foreign, stale (older than two minutes), finished, and stopped-intake cycles get ONE identical denial.</summary>
    [Fact]
    public async Task ForeignOrStaleCycle_DeniedIdentically()
    {
        var foreign = await IntakeLeaseData.SeedCycleAsync(_f.Other.TenantId);
        var stale = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId, ageMinutes: 5);
        var finished = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId, cycleStatus: "Completed");
        var stopped = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId, intakeStatus: "Stopped");
        var texts = new List<string>();
        foreach (var id in new[] { Guid.NewGuid(), foreign, stale, finished, stopped })
        {
            var response = await ProbeAsync(_f.Listed.TenantId, id);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            texts.Add(problem.RootElement.GetProperty("detail").GetString()!);
        }

        Assert.Single(texts.Distinct());
        Assert.Empty(await IntakeLeaseData.LeasesAsync(foreign));
    }

    /// <summary>EI-C05: one open lease per cycle.</summary>
    [Fact]
    public async Task OneOpenLeasePerCycle()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync(_f.Listed.TenantId, cycle)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProbeAsync(_f.Listed.TenantId, cycle)).StatusCode);
        Assert.Single(await IntakeLeaseData.LeasesAsync(cycle));
    }

    /// <summary>EI-C05: a configured 30-minute cycle TTL is clamped to 10 minutes.</summary>
    [Fact]
    public async Task TtlClamped()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync(_f.Listed.TenantId, cycle)).StatusCode);
        var lease = Assert.Single(await IntakeLeaseData.LeasesAsync(cycle));
        Assert.Equal(TimeSpan.FromMinutes(10), lease.ExpiresAt - lease.IssuedAt);
    }

    /// <summary>EI-C05: two ids, no id and an empty id are a 400.</summary>
    [Fact]
    public async Task BothIdsOrNeither_400()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Listed.TenantId);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/credentials/probe", new { intakeCycleId = cycle, relationalJobId = Guid.NewGuid() }, _f.Listed.TenantId)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/credentials/probe", new { }, _f.Listed.TenantId)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/credentials/probe", new { intakeCycleId = Guid.Empty }, _f.Listed.TenantId)).StatusCode);
        Assert.Empty(await IntakeLeaseData.LeasesAsync(cycle));
    }
}

/// <summary>Hosts the Broker with a probe cap of two per tenant per hour (EI-C42: the cap counts intake leases).</summary>
public sealed class IntakeProbeCapFixture : IAsyncLifetime
{
    /// <summary>A tenant whose Mailbox scope is bound with imap.example.test:993 listed.</summary>
    public SeededRun Tenant { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Tenant = await BrokerTestData.SeedRunAsync(500, "Running");
        await HostBindingData.BindAsync(Tenant.TenantId, IntakeLeaseData.Scope, "imap.example.test", 993);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            builder.UseSetting($"Secrets:Development:credentials/{Tenant.TenantId:D}/Mailbox/mailbox-intake", "{\"username\":\"ap@example.test\",\"password\":\"" + IntakeLeaseData.PasswordMarker + "\"}");
            builder.UseSetting("CredentialBrokerPolicy:ProbeMaxPerTenantPerHour", "2");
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

/// <summary>EI-C42 (C42 note): the Broker's per-tenant probe cap counts intake cycle leases like connection-test and relational-job probes.</summary>
public sealed class BrokerIntakeProbeCapTests : IClassFixture<IntakeProbeCapFixture>
{
    private readonly IntakeProbeCapFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The capped host.</param>
    public BrokerIntakeProbeCapTests(IntakeProbeCapFixture fixture) => _f = fixture;

    private async Task<HttpResponseMessage> PostAsync(string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(_f.Tenant.TenantId) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    /// <summary>With a cap of two, two intake cycles are granted (and revoked, so the open-lease rule is not what stops the third); the third cycle in the hour is refused with
    /// the lease-limit text and gets no lease; the denial is audited as broker.probe.denied with ProbeCapExceeded.</summary>
    [Fact]
    public async Task ProbeCap_CountsIntakeLeases()
    {
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Tenant.TenantId);
            var granted = await PostAsync("/credentials/probe", new { intakeCycleId = cycle });
            Assert.Equal(HttpStatusCode.OK, granted.StatusCode);
            var lease = Assert.Single(await IntakeLeaseData.LeasesAsync(cycle));
            Assert.Equal(HttpStatusCode.NoContent, (await PostAsync("/credentials/revoke", new { leaseId = lease.LeaseId })).StatusCode);
        }

        var third = await IntakeLeaseData.SeedCycleAsync(_f.Tenant.TenantId);
        var refused = await PostAsync("/credentials/probe", new { intakeCycleId = third });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("lease limit", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(await IntakeLeaseData.LeasesAsync(third));
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = N'broker.probe.denied' AND ReasonCode LIKE N'%Cap%';";
        command.Parameters.AddWithValue("@T", _f.Tenant.TenantId);
        Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
    }
}
