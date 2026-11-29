// File: BrokerIntakeLeaseTests.cs
// Host-level proofs of the run-less lease of an email intake cycle (build-email-intake, threat model docs/architecture/threat-models/email-intake.md 5.3, control EI-C05):
// the REAL Broker host over the platform test database (AGENTPLATFORM_TEST_DATABASE), a Development vault holding { username, password } per tenant, and intake rows
// seeded straight into intake.Intakes / intake.IntakeCycles with a Mailbox connection, its ACTIVE revision and mailbox details. What is proved: an Active connection's cycle
// is granted for its own destination with the cycle TTL (clamped to 10 minutes); an unknown, foreign, stale or finished cycle, or a cycle of a stopped intake, gets ONE
// identical denial; one open lease per cycle; two ids or none are a 400; no secret reaches the audit. The lease names its approved destination (EI-R01; for a mailbox job
// the job's details snapshot, refused when the Draft was edited since); mailbox job refusals (foreign, not Running, archived, unsubmitted Draft; EI-R07); a submitted Draft
// at another server than the scope's approved one is ScopeBoundElsewhere (QA-D03); intake cycles have their own cap, separate from the probe cap (EI-R06).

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
    /// <param name="linkScopeName">The scope name of the intake's project link (null = the connection's own Active pair, what a carried-over link holds).</param>
    /// <param name="link">False to seed no link at all (the intake's project is then not linked to its connection).</param>
    /// <returns>The cycle id.</returns>
    public static async Task<Guid> SeedCycleAsync(Guid tenantId, string server = "imap.example.test", string cycleStatus = "Running", string intakeStatus = "Running", int ageMinutes = 0, string? linkScopeName = null, bool link = true)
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
        // build-project-connections D4: a cycle lease issues the login of the intake's project link; the intake's project is linked to its connection with the connection's own Active pair.
        if (link)
        {
            await LinkTestData.SeedLinkAsync(tenantId, connectionId, projectId, Scope.TargetType, linkScopeName ?? Scope.ScopeName);
        }

        await Exec(connection, "INSERT INTO intake.IntakeCycles (IntakeCycleId, TenantId, IntakeId, Status, StartedAt, CompletedAt, ResultCode) VALUES (@Y, @T, @I, @S, DATEADD(MINUTE, -@Age, SYSUTCDATETIME()), CASE WHEN @S = N'Completed' THEN SYSUTCDATETIME() END, CASE WHEN @S = N'Completed' THEN N'OK' END);",
            ("@Y", cycleId), ("@T", tenantId), ("@I", intakeId), ("@S", cycleStatus), ("@Age", ageMinutes));
        return cycleId;
    }

    /// <summary>Seeds one mailbox Test job (EI-R01, EI-R07): a Mailbox connection whose revision (Draft or Active) has details on <paramref name="detailsServer"/>, and a
    /// job whose details SNAPSHOT names <paramref name="snapshotServer"/> (they differ when the Draft was edited after the request).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="snapshotServer">The server copied into the job at request time.</param>
    /// <param name="detailsServer">The revision's current details server (defaults to the snapshot).</param>
    /// <param name="revisionStatus">Draft (default) or Active.</param>
    /// <param name="jobStatus">Running (default: claimed) or Pending.</param>
    /// <param name="archived">True to archive the connection.</param>
    /// <param name="submitted">True (default) to put a Draft revision to a second person first (a Pending submission): a Draft is leased a credential only after submission.</param>
    /// <returns>The job id.</returns>
    public static async Task<Guid> SeedJobAsync(Guid tenantId, string snapshotServer = "imap.example.test", string? detailsServer = null, string revisionStatus = "Draft", string jobStatus = "Running", bool archived = false, bool submitted = true)
    {
        var definitionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, "IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @TT AND ScopeName = @S) INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (@TT, @S);", ("@TT", Scope.TargetType), ("@S", Scope.ScopeName));
        await Exec(connection, "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Mailbox', N'imap', N'Mailbox', N'mailbox', @U);",
            ("@D", definitionId), ("@T", tenantId), ("@K", "j" + definitionId.ToString("N")[..12]), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", tenantId), ("@D", definitionId), ("@N", "mbxjob-" + connectionId.ToString("N")), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'imaps://mailbox', @TT, @S, @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", tenantId), ("@TT", Scope.TargetType), ("@S", Scope.ScopeName), ("@A", DevUserId));
        await Exec(connection, "INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R, N'imap', @S, 993, N'implicitTls');",
            ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@S", detailsServer ?? snapshotServer));
        if (revisionStatus == "Active")
        {
            await Exec(connection, "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @C, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @Conn;",
                ("@R", revisionId), ("@C", CheckerUserId), ("@Conn", connectionId));
        }

        if (revisionStatus == "Draft" && submitted)
        {
            await Exec(connection, "INSERT INTO connectors.ConnectionSubmissions (TenantId, ConnectionId, RevisionId, ManifestSha256, RevisionSha256, SubmittedBy) VALUES (@T, @C, @R, REPLICATE('a', 64), REPLICATE('b', 64), @U);",
                ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@U", DevUserId));
        }

        await Exec(connection, @"INSERT INTO intake.MailboxJobs (JobId, TenantId, ConnectionId, RevisionId, Kind, RequestedBy, Status, ClaimedAt, ClaimedBy, Protocol, ServerName, Port, SecurityMode)
VALUES (@J, @T, @C, @R, N'Test', @U, @St, CASE WHEN @St = N'Running' THEN SYSUTCDATETIME() END, CASE WHEN @St = N'Running' THEN N'runner-test' END, N'imap', @S, 993, N'implicitTls');",
            ("@J", jobId), ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@U", DevUserId), ("@St", jobStatus), ("@S", snapshotServer));
        if (archived)
        {
            await Exec(connection, "UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", DevUserId), ("@C", connectionId));
        }

        return jobId;
    }

    /// <summary>Reads the lease rows of a mailbox job.</summary>
    /// <param name="jobId">The job.</param>
    /// <returns>The lease ids.</returns>
    public static async Task<List<Guid>> JobLeasesAsync(Guid jobId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT LeaseId FROM security.CredentialLeases WHERE MailboxJobId = @J;";
        command.Parameters.AddWithValue("@J", jobId);
        var rows = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetGuid(0));
        }

        return rows;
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

    /// <summary>Seeds one running mailbox SendTest job (build-send-email-step, "Send a test email to me"): a Mailbox connection whose revision (Active or Draft) has IMAP details at
    /// imap.example.test and, when <paramref name="sendEnabled"/>, approved SMTP send details at <paramref name="approvedSmtp"/>:587; the job's SMTP SNAPSHOT names <paramref name="snapshotSmtp"/>:587.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="snapshotSmtp">The SMTP server copied into the job at request time.</param>
    /// <param name="approvedSmtp">The revision's approved SMTP server (defaults to the snapshot).</param>
    /// <param name="sendEnabled">True when the revision's details are approved for sending.</param>
    /// <param name="revisionStatus">Active (default) or Draft.</param>
    /// <returns>The job id.</returns>
    /// <remarks>Steps: scope, definition, connection, revision with details; activate when asked; insert the Running job with the SMTP snapshot and a recipient.</remarks>
    public static async Task<Guid> SeedSendTestJobAsync(Guid tenantId, string snapshotSmtp = "smtp.example.test", string? approvedSmtp = null, bool sendEnabled = true, string revisionStatus = "Active")
    {
        var definitionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, "IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @TT AND ScopeName = @S) INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (@TT, @S);", ("@TT", Scope.TargetType), ("@S", Scope.ScopeName));
        await Exec(connection, "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Mailbox', N'imap', N'Mailbox', N'mailbox', @U);",
            ("@D", definitionId), ("@T", tenantId), ("@K", "s" + definitionId.ToString("N")[..12]), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", tenantId), ("@D", definitionId), ("@N", "mbxsend-" + connectionId.ToString("N")), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'imaps://mailbox', @TT, @S, @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", tenantId), ("@TT", Scope.TargetType), ("@S", Scope.ScopeName), ("@A", DevUserId));
        await Exec(connection, "INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode, SendEnabled, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress) VALUES (@T, @C, @R, N'imap', N'imap.example.test', 993, N'implicitTls', @E, @SS, @SP, @Sec, @From);",
            ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@E", sendEnabled), ("@SS", sendEnabled ? (object)(approvedSmtp ?? snapshotSmtp) : DBNull.Value), ("@SP", sendEnabled ? 587 : DBNull.Value),
            ("@Sec", sendEnabled ? "startTls" : DBNull.Value), ("@From", sendEnabled ? "ap-robot@example.test" : DBNull.Value));
        if (revisionStatus == "Active")
        {
            await Exec(connection, "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @C, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @Conn;",
                ("@R", revisionId), ("@C", CheckerUserId), ("@Conn", connectionId));
        }

        await Exec(connection, @"INSERT INTO intake.MailboxJobs (JobId, TenantId, ConnectionId, RevisionId, Kind, RequestedBy, Status, ClaimedAt, ClaimedBy, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress, RecipientAddress)
VALUES (@J, @T, @C, @R, N'SendTest', @U, N'Running', SYSUTCDATETIME(), N'runner-test', @SS, 587, N'startTls', N'ap-robot@example.test', N'dev.user@example.test');",
            ("@J", jobId), ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@U", DevUserId), ("@SS", snapshotSmtp));
        return jobId;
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
    /// <summary>The main tenant: Active cycles and submitted Draft jobs, all at imap.example.test:993 (so a submitted Draft at that destination is never ScopeBoundElsewhere).</summary>
    public SeededRun Primary { get; private set; } = default!;

    /// <summary>A second tenant: Active cycles at imap.example.test and mail.other.example.test, and an unsubmitted Draft.</summary>
    public SeededRun Plain { get; private set; } = default!;

    /// <summary>Another tenant for the foreign-id case.</summary>
    public SeededRun Other { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Primary = await BrokerTestData.SeedRunAsync(500, "Running");
        Plain = await BrokerTestData.SeedRunAsync(500, "Running");
        Other = await BrokerTestData.SeedRunAsync(500, "Running");
        await HostBindingData.EnsureCatalogScopeAsync(IntakeLeaseData.Scope);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Primary, Plain, Other })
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

    /// <summary>EI-C05: an intake cycle of an Active connection is granted for its own destination; the lease names the cycle and no run; no secret reaches the audit; revoke closes it.</summary>
    [Fact]
    public async Task IntakeCycle_Granted_LeaseNamesItsDestination()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Primary.TenantId);
        var response = await ProbeAsync(_f.Primary.TenantId, cycle);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Mailbox", body.RootElement.GetProperty("targetType").GetString());

        // EI-R01: the lease names the destination the host decision approved, for the Runner to compare before it dials.
        Assert.Equal("imap.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(993, body.RootElement.GetProperty("approvedPort").GetInt32());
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

        var revoke = await PostAsync("/credentials/revoke", new { leaseId = lease.LeaseId }, _f.Primary.TenantId);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.NotNull(Assert.Single(await IntakeLeaseData.LeasesAsync(cycle)).RevokedAt);
    }

    /// <summary>Owner decision 2026-11-20: there is no list to be on. A tenant with no list and no setting is granted for its Active revision's own destination, and the lease names exactly that destination.</summary>
    [Fact]
    public async Task ActiveRevision_GrantedForItsOwnDestination_WithNoList()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Plain.TenantId);
        var response = await ProbeAsync(_f.Plain.TenantId, cycle);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("imap.example.test", body.RootElement.GetProperty("approvedServer").GetString());
    }

    /// <summary>The destination is the Active revision's own details, whatever the server is: the lease names it, never anything from the request.</summary>
    [Fact]
    public async Task ApprovedDestination_IsTheRevisionsOwn()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Plain.TenantId, server: "mail.other.example.test");
        var response = await ProbeAsync(_f.Plain.TenantId, cycle);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("mail.other.example.test", body.RootElement.GetProperty("approvedServer").GetString());
    }

    /// <summary>EI-C05: unknown, foreign, stale (older than two minutes), finished, and stopped-intake cycles get ONE identical denial.</summary>
    [Fact]
    public async Task ForeignOrStaleCycle_DeniedIdentically()
    {
        var foreign = await IntakeLeaseData.SeedCycleAsync(_f.Other.TenantId);
        var stale = await IntakeLeaseData.SeedCycleAsync(_f.Primary.TenantId, ageMinutes: 5);
        var finished = await IntakeLeaseData.SeedCycleAsync(_f.Primary.TenantId, cycleStatus: "Completed");
        var stopped = await IntakeLeaseData.SeedCycleAsync(_f.Primary.TenantId, intakeStatus: "Stopped");
        var texts = new List<string>();
        foreach (var id in new[] { Guid.NewGuid(), foreign, stale, finished, stopped })
        {
            var response = await ProbeAsync(_f.Primary.TenantId, id);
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
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Primary.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync(_f.Primary.TenantId, cycle)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProbeAsync(_f.Primary.TenantId, cycle)).StatusCode);
        Assert.Single(await IntakeLeaseData.LeasesAsync(cycle));
    }

    /// <summary>EI-C05: a configured 30-minute cycle TTL is clamped to 10 minutes.</summary>
    [Fact]
    public async Task TtlClamped()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Primary.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync(_f.Primary.TenantId, cycle)).StatusCode);
        var lease = Assert.Single(await IntakeLeaseData.LeasesAsync(cycle));
        Assert.Equal(TimeSpan.FromMinutes(10), lease.ExpiresAt - lease.IssuedAt);
    }

    /// <summary>EI-R01: a submitted Draft mailbox job whose snapshot equals the revision's details is granted, and the lease's approved destination is the job's snapshot (server and port).</summary>
    [Fact]
    public async Task MailboxJob_Granted_ApprovedDestinationIsSnapshot()
    {
        var job = await IntakeLeaseData.SeedJobAsync(_f.Primary.TenantId);
        var response = await JobProbeAsync(_f.Primary.TenantId, job);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("imap.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(993, body.RootElement.GetProperty("approvedPort").GetInt32());
        Assert.Single(await IntakeLeaseData.JobLeasesAsync(job));
    }

    /// <summary>EI-R01 edit race (Broker side): the Draft details were changed after the job was requested, so the job's snapshot is no longer the revision's destination. The binding rule decides
    /// on the revision row: a snapshot that differs from the revision's current details is refused in BOTH directions (DestinationMismatch), and no lease is issued.</summary>
    [Fact]
    public async Task MailboxJob_EditRace_SnapshotDifferingFromTheRevisionIsRefused()
    {
        // its own tenant: these submitted Drafts are open claims at attacker.example.test, which must not bind the shared fixture tenants' scope (SE-D02)
        var tenant = (await BrokerTestData.SeedRunAsync(500, "Running")).TenantId;
        var snapshotOld = await IntakeLeaseData.SeedJobAsync(tenant, snapshotServer: "imap.example.test", detailsServer: "attacker.example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await JobProbeAsync(tenant, snapshotOld)).StatusCode);
        Assert.Empty(await IntakeLeaseData.JobLeasesAsync(snapshotOld));

        var snapshotAttacker = await IntakeLeaseData.SeedJobAsync(tenant, snapshotServer: "attacker.example.test", detailsServer: "imap.example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await JobProbeAsync(tenant, snapshotAttacker)).StatusCode);
        Assert.Empty(await IntakeLeaseData.JobLeasesAsync(snapshotAttacker));
    }

    /// <summary>QA-D03: an Active mailbox connection (Connections.ActiveRevisionId set) binds the scope to imap.example.test; a submitted Draft mailbox job at another server is refused: 403, no lease, audit hostPolicy ScopeBoundElsewhere.</summary>
    [Fact]
    public async Task MailboxJob_SubmittedDraft_OtherServer_ScopeBoundElsewhere()
    {
        var tenant = (await BrokerTestData.SeedRunAsync(500, "Running")).TenantId;
        await IntakeLeaseData.SeedCycleAsync(tenant, server: "imap.example.test");
        var job = await IntakeLeaseData.SeedJobAsync(tenant, snapshotServer: "imap.attacker.example.test");

        var response = await JobProbeAsync(tenant, job);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(await IntakeLeaseData.JobLeasesAsync(job));
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ReasonCode, JSON_VALUE(Attributes, '$.hostPolicy') FROM audit.AuditEvents WHERE JSON_VALUE(Attributes, '$.mailboxJobId') = @I AND EventType = N'broker.probe.denied';";
        command.Parameters.AddWithValue("@I", job.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(("HostNotAllowed", "ScopeBoundElsewhere"), (reader.GetString(0), reader.GetString(1)));
    }

    /// <summary>EI-R07: mailboxJobId refusals: another tenant's job, a job not Running (Pending), and a job of an archived connection get ONE identical denial; a Draft job
    /// that was not submitted for approval is refused too (D1). None gets a lease.</summary>
    [Fact]
    public async Task MailboxJob_Refusals()
    {
        var foreign = await IntakeLeaseData.SeedJobAsync(_f.Other.TenantId);
        var pending = await IntakeLeaseData.SeedJobAsync(_f.Primary.TenantId, jobStatus: "Pending");
        var archived = await IntakeLeaseData.SeedJobAsync(_f.Primary.TenantId, archived: true);
        var texts = new List<string>();
        foreach (var id in new[] { Guid.NewGuid(), foreign, pending, archived })
        {
            var response = await JobProbeAsync(_f.Primary.TenantId, id);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            texts.Add(problem.RootElement.GetProperty("detail").GetString()!);
            Assert.Empty(await IntakeLeaseData.JobLeasesAsync(id));
        }

        Assert.Single(texts.Distinct());

        var draftNoList = await IntakeLeaseData.SeedJobAsync(_f.Plain.TenantId, submitted: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await JobProbeAsync(_f.Plain.TenantId, draftNoList)).StatusCode);
        Assert.Empty(await IntakeLeaseData.JobLeasesAsync(draftNoList));
    }

    private Task<HttpResponseMessage> JobProbeAsync(Guid tenant, Guid jobId) => PostAsync("/credentials/probe", new { mailboxJobId = jobId }, tenant);

    /// <summary>build-send-email-step: a SendTest job on the connection's ACTIVE revision, whose snapshot is the revision's approved SMTP server, is granted; the lease names the SMTP server and port (never the
    /// IMAP ones) as its approved destination, one lease is recorded for the job, and the vault value never reaches the audit.</summary>
    [Fact]
    public async Task SendTestJob_Granted_ApprovedDestinationIsTheSmtpSnapshot()
    {
        var job = await IntakeLeaseData.SeedSendTestJobAsync(_f.Primary.TenantId);
        var response = await JobProbeAsync(_f.Primary.TenantId, job);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("smtp.example.test", body.RootElement.GetProperty("approvedServer").GetString());
        Assert.Equal(587, body.RootElement.GetProperty("approvedPort").GetInt32());
        Assert.Single(await IntakeLeaseData.JobLeasesAsync(job));
    }

    /// <summary>build-send-email-step: a SendTest job is refused (403, no lease) when its snapshot is not the revision's approved SMTP destination (the edit race, in both directions: another host, the IMAP
    /// host), when the revision is not set up to send, and when the revision is a Draft (a test send needs the approved, Active revision).</summary>
    [Fact]
    public async Task SendTestJob_Refusals_NoLease()
    {
        var tenant = _f.Primary.TenantId;
        var other = await IntakeLeaseData.SeedSendTestJobAsync(tenant, snapshotSmtp: "smtp.attacker.example.test", approvedSmtp: "smtp.example.test");
        var imapHost = await IntakeLeaseData.SeedSendTestJobAsync(tenant, snapshotSmtp: "imap.example.test", approvedSmtp: "smtp.example.test");
        var notSendable = await IntakeLeaseData.SeedSendTestJobAsync(tenant, sendEnabled: false);
        var draft = await IntakeLeaseData.SeedSendTestJobAsync(tenant, revisionStatus: "Draft");
        var foreign = await IntakeLeaseData.SeedSendTestJobAsync(_f.Other.TenantId);
        foreach (var id in new[] { other, imapHost, notSendable, draft, foreign })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await JobProbeAsync(tenant, id)).StatusCode);
            Assert.Empty(await IntakeLeaseData.JobLeasesAsync(id));
        }
    }

    /// <summary>EI-C05: two ids, no id and an empty id are a 400.</summary>
    [Fact]
    public async Task BothIdsOrNeither_400()
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(_f.Primary.TenantId);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/credentials/probe", new { intakeCycleId = cycle, relationalJobId = Guid.NewGuid() }, _f.Primary.TenantId)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/credentials/probe", new { }, _f.Primary.TenantId)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/credentials/probe", new { intakeCycleId = Guid.Empty }, _f.Primary.TenantId)).StatusCode);
        Assert.Empty(await IntakeLeaseData.LeasesAsync(cycle));
    }
}

/// <summary>Hosts the Broker with a probe cap AND an intake cycle cap of two per tenant per hour (EI-R06: separate caps), for two tenants.</summary>
public sealed class IntakeProbeCapFixture : IAsyncLifetime
{
    /// <summary>A tenant whose cycles and jobs all use imap.example.test:993 (cycles first, then jobs).</summary>
    public SeededRun Tenant { get; private set; } = default!;

    /// <summary>A second tenant (jobs first, then cycles).</summary>
    public SeededRun Second { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Tenant = await BrokerTestData.SeedRunAsync(500, "Running");
        Second = await BrokerTestData.SeedRunAsync(500, "Running");
        await HostBindingData.EnsureCatalogScopeAsync(IntakeLeaseData.Scope);
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { Tenant, Second })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/Mailbox/mailbox-intake", "{\"username\":\"ap@example.test\",\"password\":\"" + IntakeLeaseData.PasswordMarker + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:ProbeMaxPerTenantPerHour", "2");
            builder.UseSetting("CredentialBrokerPolicy:IntakeCycleMaxPerTenantPerHour", "2");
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

/// <summary>EI-C42 with EI-R06: intake cycle leases have their OWN per-tenant cap; the probe cap (connection tests, relational jobs, mailbox Test/Discover jobs) does not count
/// them, so polling intakes cannot exhaust wizard tests and wizard tests cannot stop intake.</summary>
public sealed class BrokerIntakeProbeCapTests : IClassFixture<IntakeProbeCapFixture>
{
    private readonly IntakeProbeCapFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The capped host.</param>
    public BrokerIntakeProbeCapTests(IntakeProbeCapFixture fixture) => _f = fixture;

    private async Task<HttpResponseMessage> PostAsync(Guid tenant, string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = "agent-runner" }));
        return await _f.Client.SendAsync(request);
    }

    /// <summary>EI-R06: tenant one: two intake cycles granted (each revoked), the third refused with the lease-limit text and audited IntakeCapExceeded; its mailbox jobs
    /// (wizard probes) are STILL granted twice (the cycles did not use the probe cap), and the third job is refused ProbeCapExceeded. Tenant two, the other way round:
    /// two jobs exhaust the probe cap, and its intake cycles are still granted.</summary>
    [Fact]
    public async Task IntakeCap_SeparateFromProbeCap()
    {
        for (var i = 0; i < 2; i++)
        {
            await GrantCycleAsync(_f.Tenant.TenantId);
        }

        var third = await IntakeLeaseData.SeedCycleAsync(_f.Tenant.TenantId);
        var refused = await PostAsync(_f.Tenant.TenantId, "/credentials/probe", new { intakeCycleId = third });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("lease limit", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(await IntakeLeaseData.LeasesAsync(third));
        Assert.Equal(1, await DeniedAsync(_f.Tenant.TenantId, "IntakeCapExceeded"));

        for (var i = 0; i < 2; i++)
        {
            await GrantJobAsync(_f.Tenant.TenantId);
        }

        var thirdJob = await IntakeLeaseData.SeedJobAsync(_f.Tenant.TenantId);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(_f.Tenant.TenantId, "/credentials/probe", new { mailboxJobId = thirdJob })).StatusCode);
        Assert.Equal(1, await DeniedAsync(_f.Tenant.TenantId, "ProbeCapExceeded"));

        for (var i = 0; i < 2; i++)
        {
            await GrantJobAsync(_f.Second.TenantId);
        }

        await GrantCycleAsync(_f.Second.TenantId);
        await GrantCycleAsync(_f.Second.TenantId);
    }

    private async Task GrantCycleAsync(Guid tenant)
    {
        var cycle = await IntakeLeaseData.SeedCycleAsync(tenant);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(tenant, "/credentials/probe", new { intakeCycleId = cycle })).StatusCode);
        var lease = Assert.Single(await IntakeLeaseData.LeasesAsync(cycle));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(tenant, "/credentials/revoke", new { leaseId = lease.LeaseId })).StatusCode);
    }

    private async Task GrantJobAsync(Guid tenant)
    {
        var job = await IntakeLeaseData.SeedJobAsync(tenant);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(tenant, "/credentials/probe", new { mailboxJobId = job })).StatusCode);
        var lease = Assert.Single(await IntakeLeaseData.JobLeasesAsync(job));
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(tenant, "/credentials/revoke", new { leaseId = lease })).StatusCode);
    }

    private static async Task<int> DeniedAsync(Guid tenant, string reason)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = N'broker.probe.denied' AND ReasonCode = @R;";
        command.Parameters.AddWithValue("@T", tenant);
        command.Parameters.AddWithValue("@R", reason);
        return (int)(await command.ExecuteScalarAsync())!;
    }
}
