// File: BrokerProbeLeaseTests.cs
// The run-less PROBE lease of build-connector-credentials part 3 (POST /credentials/probe), over the REAL Broker host (WebApplicationFactory over Program:
// real authentication and authorization, the EF lease store, the shared audit component writing audit.AuditEvents) and a real SQL Server database, with
// connection tests seeded straight into connectors.ConnectionTests and its revision. It proves:
//   * a lease is granted for a claimed (Running) row, with the scope DERIVED FROM THE ROW; a request that names another target, scope or tenant has them ignored;
//   * a foreign tenant's test, an unknown id, a Pending, Completed or Expired row, and a row without a credential scope are ALL denied with one identical answer;
//   * no token is 401, a token without svc.credentials.probe is 403;
//   * the TTL is the short probe TTL; a second request while a lease is unrevoked is denied and allowed again after the revoke; the tenant's hourly quota
//     bounds probe leases (and the per-tenant probe cap does, in the service-level tests);
//   * audit rows broker.probe.granted and broker.probe.denied carry RunId NULL, the connectionTestId attribute and no secret value anywhere;
//   * a failed REQUIRED audit write issues no lease and closes the record;
//   * revoke by the owner tenant works, by a foreign tenant is the one 404; the reaper closes expired run-less records;
//   * the table's constraint (exactly one of RunId and ConnectionTestId), the one-open-lease index and the append-only grants (the application role may set
//     RevokedAt only).

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using AgentPlatform.Audit.Application;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Seeds connection tests (definition, connection, revision, test row) straight into the connector tables.</summary>
public static class ProbeTestData
{
    /// <summary>The scope every seeded revision points at unless a test says otherwise.</summary>
    public static readonly CredentialScope Scope = new("HttpApi", "probe-key");

    /// <summary>A marker in the vault value; it must appear in no audit column, attribute or table.</summary>
    public const string SecretMarker = "probe-secret-VALUE-4711";

    private static readonly Guid DevUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A second seeded user: the activator of a revision cannot be its author (SQL trigger), so the Active revision is activated by this one.</summary>
    private static readonly Guid CheckerUserId = Guid.Parse("22222222-2222-2222-2222-222222222301");

    /// <summary>Seeds one connection test for a tenant.</summary>
    /// <param name="tenantId">The tenant that owns the connection.</param>
    /// <param name="status">Pending, Running, Completed or Expired.</param>
    /// <param name="scope">The revision's credential scope, or null for none.</param>
    /// <param name="revisionStatus">Active (the default: only an Active revision is leased a credential, CC-F02), Draft or Discarded.</param>
    /// <returns>The test id.</returns>
    public static async Task<Guid> SeedTestAsync(Guid tenantId, string status = "Running", CredentialScope? scope = default, string revisionStatus = "Active")
    {
        var effective = scope ?? Scope;
        var definitionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var testId = Guid.NewGuid();
        await using var connection = await BrokerTestData.OpenAsync();
        await Exec(connection, "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'HttpApi', N'generic', N'Probe', N'http', @U);",
            ("@D", definitionId), ("@T", tenantId), ("@K", "p" + definitionId.ToString("N")[..12]), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", tenantId), ("@D", definitionId), ("@N", "probe-" + connectionId.ToString("N")), ("@U", DevUserId));
        await Exec(connection, "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://example.test/v1', @TT, @S, 1000, @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", tenantId), ("@TT", scope is null && status == "NoScope" ? DBNull.Value : effective.TargetType), ("@S", scope is null && status == "NoScope" ? DBNull.Value : effective.ScopeName), ("@A", DevUserId));
        if (revisionStatus == "Active")
        {
            await Exec(connection, "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @C, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", revisionId), ("@C", CheckerUserId));
        }

        if (revisionStatus == "Discarded")
        {
            await Exec(connection, "UPDATE connectors.ConnectionRevisions SET Status = N'Discarded' WHERE RevisionId = @R;", ("@R", revisionId));
        }

        await Exec(connection, "INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy) VALUES (@I, @T, @C, @R, @U);",
            ("@I", testId), ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@U", DevUserId));
        if (status is "Running" or "Completed" or "NoScope")
        {
            await Exec(connection, "UPDATE connectors.ConnectionTests SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'probe-test' WHERE TestId = @I;", ("@I", testId));
        }

        if (status == "Completed")
        {
            await Exec(connection, "UPDATE connectors.ConnectionTests SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK', HttpStatus = 200, ElapsedMs = 5 WHERE TestId = @I;", ("@I", testId));
        }

        if (status == "Expired")
        {
            await Exec(connection, "UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME() WHERE TestId = @I;", ("@I", testId));
        }

        return testId;
    }

    /// <summary>Reads the lease rows of a test (all of them, newest last).</summary>
    /// <param name="testId">The test.</param>
    /// <returns>Rows of (LeaseId, RunId, TenantId, TargetType, ScopeName, IssuedToClientId, IssuedAt, ExpiresAt, RevokedAt).</returns>
    public static async Task<List<(Guid LeaseId, Guid? RunId, Guid TenantId, string TargetType, string ScopeName, string Client, DateTime IssuedAt, DateTime ExpiresAt, DateTime? RevokedAt)>> LeasesAsync(Guid testId)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT LeaseId, RunId, TenantId, TargetType, ScopeName, IssuedToClientId, IssuedAt, ExpiresAt, RevokedAt FROM security.CredentialLeases WHERE ConnectionTestId = @I ORDER BY IssuedAt;";
        command.Parameters.AddWithValue("@I", testId);
        var rows = new List<(Guid, Guid?, Guid, string, string, string, DateTime, DateTime, DateTime?)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetDateTime(6), reader.GetDateTime(7), reader.IsDBNull(8) ? null : reader.GetDateTime(8)));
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

/// <summary>Seeds tenants and accounts and hosts the Broker with a Development vault holding a probe secret per tenant.</summary>
public sealed class BrokerProbeFixture : IAsyncLifetime
{
    /// <summary>Tenant A: quota 500.</summary>
    public SeededRun TenantA { get; private set; } = default!;

    /// <summary>Tenant B: quota 500.</summary>
    public SeededRun TenantB { get; private set; } = default!;

    /// <summary>A tenant whose hourly lease quota is 2.</summary>
    public SeededRun Quota2 { get; private set; } = default!;

    /// <summary>A tenant with no vault secret (a backend failure).</summary>
    public SeededRun NoSecret { get; private set; } = default!;

    /// <summary>An active account holding lease and revoke but NOT probe.</summary>
    public string NoProbeClient { get; private set; } = string.Empty;

    /// <summary>The switchable audit writer.</summary>
    internal SwitchableAuditWriter Writer { get; private set; } = default!;

    /// <summary>The host.</summary>
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;

    /// <summary>A client of the host.</summary>
    public HttpClient Client { get; private set; } = default!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        TenantA = await BrokerTestData.SeedRunAsync(500, "Running");
        TenantB = await BrokerTestData.SeedRunAsync(500, "Running");
        Quota2 = await BrokerTestData.SeedRunAsync(2, "Running");
        NoSecret = await BrokerTestData.SeedRunAsync(500, "Running");
        NoProbeClient = await BrokerTestData.SeedServiceAccountAsync("probe-no-permission", true, "svc.credentials.lease", "svc.credentials.revoke");

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("Secrets:Provider", "Development");
            foreach (var tenant in new[] { TenantA, TenantB, Quota2 })
            {
                builder.UseSetting($"Secrets:Development:credentials/{tenant.TenantId:D}/{ProbeTestData.Scope.TargetType}/{ProbeTestData.Scope.ScopeName}", "{\"apiKey\":\"" + ProbeTestData.SecretMarker + "\"}");
            }

            builder.UseSetting("CredentialBrokerPolicy:MaxTtl", "00:10:00");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            builder.ConfigureServices(services =>
                services.Replace(ServiceDescriptor.Singleton<IAuditWriter>(sp => new SwitchableAuditWriter(ActivatorUtilities.CreateInstance<AuditWriter>(sp)))));
        });
        Client = Factory.CreateClient();
        Writer = (SwitchableAuditWriter)Factory.Services.GetRequiredService<IAuditWriter>();
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        Client.Dispose();
        Factory.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>Host-level tests of POST /credentials/probe.</summary>
public sealed class BrokerProbeLeaseTests : IClassFixture<BrokerProbeFixture>
{
    private readonly BrokerProbeFixture _f;

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host and seed.</param>
    public BrokerProbeLeaseTests(BrokerProbeFixture fixture) => _f = fixture;

    private static string Token(Guid tenant, string clientId = "agent-runner") => ServiceTokens.Mint(new TokenSpec(tenant) { ClientId = clientId });

    private async Task<HttpResponseMessage> PostAsync(string path, object body, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await _f.Client.SendAsync(request);
    }

    private Task<HttpResponseMessage> ProbeAsync(Guid tenant, Guid testId) => PostAsync("/credentials/probe", new { connectionTestId = testId }, Token(tenant));

    private Task<HttpResponseMessage> RevokeAsync(Guid tenant, Guid leaseId) => PostAsync("/credentials/revoke", new { leaseId }, Token(tenant));

    private static async Task<List<Dictionary<string, object?>>> AuditRowsAsync(string where, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand($"SELECT * FROM audit.AuditEvents WHERE {where} ORDER BY Sequence", connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync();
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

    private static Task<List<Dictionary<string, object?>>> ByTestAsync(Guid testId, string eventType) =>
        AuditRowsAsync("EventType = @t AND JSON_VALUE(Attributes, '$.connectionTestId') = @i", ("@t", eventType), ("@i", testId.ToString("D")));

    /// <summary>A claimed row yields a lease: the secret once, the scope read from the row, no run, a short TTL, a lease record with RunId NULL, and the granted audit row.</summary>
    [Fact]
    public async Task ClaimedRow_IsGranted_WithTheScopeFromTheRow()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);

        var response = await ProbeAsync(_f.TenantA.TenantId, testId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(testId, body.GetProperty("connectionTestId").GetGuid());
        Assert.Equal("HttpApi", body.GetProperty("targetType").GetString());
        Assert.Equal("probe-key", body.GetProperty("scopeName").GetString());
        Assert.Equal(ProbeTestData.SecretMarker, body.GetProperty("secret").GetProperty("apiKey").GetString());
        var ttl = body.GetProperty("expiresAt").GetDateTimeOffset() - body.GetProperty("issuedAt").GetDateTimeOffset();
        Assert.InRange(ttl.TotalSeconds, 1, 60.5);

        var lease = Assert.Single(await ProbeTestData.LeasesAsync(testId));
        Assert.Equal(body.GetProperty("leaseId").GetGuid(), lease.LeaseId);
        Assert.Null(lease.RunId);
        Assert.Equal(_f.TenantA.TenantId, lease.TenantId);
        Assert.Equal(("HttpApi", "probe-key", "agent-runner"), (lease.TargetType, lease.ScopeName, lease.Client));
        Assert.Null(lease.RevokedAt);

        var audit = Assert.Single(await ByTestAsync(testId, "broker.probe.granted"));
        Assert.Equal(("Granted", null, "credentials"), ((string?)audit["Outcome"], (string?)audit["ReasonCode"], (string?)audit["Category"]));
        Assert.Null(audit["RunId"]);
        Assert.Equal(_f.TenantA.TenantId, audit["TenantId"]);
        Assert.Equal(lease.LeaseId, audit["LeaseId"]);
        Assert.Equal("probe-key", audit["ScopeName"]);
        Assert.Equal("agent-runner", audit["ClientId"]);
        Assert.Equal("Development", audit["VaultProvider"]);
    }

    /// <summary>The request's own target type, scope, tenant and TTL are ignored: only the test id counts, and the scope is the row's.</summary>
    [Fact]
    public async Task RequestSuppliedTargetScopeAndTenant_AreIgnored()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);

        var response = await PostAsync("/credentials/probe", new { connectionTestId = testId, targetType = "evil-target", scopeName = "evil-scope", tenantId = _f.TenantB.TenantId, runId = Guid.NewGuid(), requestedTtlSeconds = 3600 }, Token(_f.TenantA.TenantId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var lease = Assert.Single(await ProbeTestData.LeasesAsync(testId));
        Assert.Equal(("HttpApi", "probe-key", _f.TenantA.TenantId), (lease.TargetType, lease.ScopeName, lease.TenantId));
        Assert.InRange((lease.ExpiresAt - lease.IssuedAt).TotalSeconds, 1, 60.5);
    }

    /// <summary>A foreign tenant's test and an unknown id are denied with the IDENTICAL answer (status, title, detail): no oracle for test ids; both are audited.</summary>
    [Fact]
    public async Task ForeignTenantAndUnknownId_AreDeniedIdentically()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);
        var unknown = Guid.NewGuid();

        var foreign = await ProbeAsync(_f.TenantB.TenantId, testId);
        var missing = await ProbeAsync(_f.TenantB.TenantId, unknown);

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal(await foreign.Content.ReadAsStringAsync(), await missing.Content.ReadAsStringAsync());
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        var denied = Assert.Single(await ByTestAsync(testId, "broker.probe.denied"));
        Assert.Equal(("Denied", "ProbeNotAvailable"), ((string?)denied["Outcome"], (string?)denied["ReasonCode"]));
        Assert.Equal(_f.TenantB.TenantId, denied["TenantId"]);
        Assert.Null(denied["RunId"]);
        Assert.Null(denied["ScopeName"]);
        Assert.Single(await ByTestAsync(unknown, "broker.probe.denied"));
    }

    /// <summary>An unclaimed (Pending), finished (Completed or Expired), scope-less, discarded-revision or DRAFT-revision row (CC-F02: a credential is leased only for an Active revision) is denied with the same answer as an unknown id.</summary>
    [Theory]
    [InlineData("Pending")]
    [InlineData("Completed")]
    [InlineData("Expired")]
    [InlineData("NoScope")]
    [InlineData("DiscardedRevision")]
    [InlineData("DraftRevision")]
    public async Task UnclaimedFinishedOrScopelessRow_IsDeniedIdentically(string kind)
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId, kind is "DiscardedRevision" or "DraftRevision" ? "Running" : kind, revisionStatus: kind switch { "DiscardedRevision" => "Discarded", "DraftRevision" => "Draft", _ => "Active" });
        var unknown = await ProbeAsync(_f.TenantA.TenantId, Guid.NewGuid());

        var response = await ProbeAsync(_f.TenantA.TenantId, testId);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(), await response.Content.ReadAsStringAsync());
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
    }

    /// <summary>No token is 401; a token for an account without svc.credentials.probe is 403; a malformed body is 400. None issues anything.</summary>
    [Fact]
    public async Task Authentication_AndPermission_AreEnforced()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync("/credentials/probe", new { connectionTestId = testId }, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync("/credentials/probe", new { connectionTestId = testId }, Token(_f.TenantA.TenantId, _f.NoProbeClient))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("/credentials/probe", new { connectionTestId = Guid.Empty }, Token(_f.TenantA.TenantId))).StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
    }

    /// <summary>A second request for the same test is denied while the first lease is unrevoked, and allowed again once it was revoked.</summary>
    [Fact]
    public async Task SecondRequest_IsDeniedWhileUnrevoked_AndAllowedAfterRevoke()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);
        var first = await ProbeAsync(_f.TenantA.TenantId, testId);
        var firstLease = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();

        var second = await ProbeAsync(_f.TenantA.TenantId, testId);
        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        Assert.Contains("already outstanding", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Single(await ProbeTestData.LeasesAsync(testId));
        Assert.Equal("ProbeLeaseOutstanding", (string?)Assert.Single(await ByTestAsync(testId, "broker.probe.denied"))["ReasonCode"]);

        Assert.Equal(HttpStatusCode.NoContent, (await RevokeAsync(_f.TenantA.TenantId, firstLease)).StatusCode);
        var third = await ProbeAsync(_f.TenantA.TenantId, testId);
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        Assert.Equal(2, (await ProbeTestData.LeasesAsync(testId)).Count);
    }

    /// <summary>Probe leases count towards the tenant's hourly lease quota: with a quota of 2 the third is denied, whatever the tests.</summary>
    [Fact]
    public async Task HourlyQuota_BoundsProbeLeases()
    {
        var one = await ProbeAsync(_f.Quota2.TenantId, await ProbeTestData.SeedTestAsync(_f.Quota2.TenantId));
        var two = await ProbeAsync(_f.Quota2.TenantId, await ProbeTestData.SeedTestAsync(_f.Quota2.TenantId));
        var testThree = await ProbeTestData.SeedTestAsync(_f.Quota2.TenantId);
        var three = await ProbeAsync(_f.Quota2.TenantId, testThree);

        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal(HttpStatusCode.OK, two.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, three.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testThree));
        Assert.Equal("QuotaExceeded", (string?)Assert.Single(await ByTestAsync(testThree, "broker.probe.denied"))["ReasonCode"]);
    }

    /// <summary>A failed REQUIRED audit write issues no lease (503), closes the record, and a later request (the audit store back) succeeds.</summary>
    [Fact]
    public async Task AuditWriteFailure_IssuesNoLease_AndClosesTheRecord()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);
        _f.Writer.FailProbeGrants = true;
        HttpResponseMessage response;
        try
        {
            response = await ProbeAsync(_f.TenantA.TenantId, testId);
        }
        finally
        {
            _f.Writer.FailProbeGrants = false;
        }

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain(ProbeTestData.SecretMarker, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var lease = Assert.Single(await ProbeTestData.LeasesAsync(testId));
        Assert.NotNull(lease.RevokedAt);
        Assert.Empty(await ByTestAsync(testId, "broker.probe.granted"));
        Assert.Equal("AuditWriteFailed", (string?)Assert.Single(await ByTestAsync(testId, "broker.probe.failed"))["ReasonCode"]);

        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync(_f.TenantA.TenantId, testId)).StatusCode);
    }

    /// <summary>A backend that cannot issue (no vault secret) is a 503 audited as broker.probe.failed, with a record left for nothing.</summary>
    [Fact]
    public async Task BackendFailure_IsAuditedAsFailed()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.NoSecret.TenantId);

        var response = await ProbeAsync(_f.NoSecret.TenantId, testId);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Empty(await ProbeTestData.LeasesAsync(testId));
        Assert.Equal(("Error", "BackendFailed"), (Assert.Single(await ByTestAsync(testId, "broker.probe.failed")) is var row ? ((string?)row["Outcome"], (string?)row["ReasonCode"]) : default));
    }

    /// <summary>The owner tenant revokes a probe lease (204, record closed, a lease.revoked row with the test id and RunId NULL); a foreign tenant gets the one 404 and the lease stays open.</summary>
    [Fact]
    public async Task Revoke_ByOwner_Works_AndByForeignTenant_IsNotFound()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);
        var leaseId = (await (await ProbeAsync(_f.TenantA.TenantId, testId)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("leaseId").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await RevokeAsync(_f.TenantB.TenantId, leaseId)).StatusCode);
        Assert.Null(Assert.Single(await ProbeTestData.LeasesAsync(testId)).RevokedAt);

        Assert.Equal(HttpStatusCode.NoContent, (await RevokeAsync(_f.TenantA.TenantId, leaseId)).StatusCode);
        Assert.NotNull(Assert.Single(await ProbeTestData.LeasesAsync(testId)).RevokedAt);
        var revoked = Assert.Single(await AuditRowsAsync("LeaseId = @l AND EventType = 'broker.lease.revoked'", ("@l", leaseId)));
        Assert.Null(revoked["RunId"]);
        Assert.Contains(testId.ToString("D"), (string)revoked["Attributes"]!, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, (await RevokeAsync(_f.TenantA.TenantId, leaseId)).StatusCode);
    }

    /// <summary>No audit column or attribute of this tenant's probe rows holds the vault value.</summary>
    [Fact]
    public async Task NoSecretValue_AppearsInAnyAuditRow()
    {
        var testId = await ProbeTestData.SeedTestAsync(_f.TenantA.TenantId);
        Assert.Equal(HttpStatusCode.OK, (await ProbeAsync(_f.TenantA.TenantId, testId)).StatusCode);

        var rows = await AuditRowsAsync("TenantId = @t", ("@t", _f.TenantA.TenantId));

        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            foreach (var (column, value) in row)
            {
                Assert.DoesNotContain(ProbeTestData.SecretMarker, Convert.ToString(value) ?? string.Empty, StringComparison.Ordinal);
                _ = column;
            }
        }
    }
}

/// <summary>Service-level tests (fakes for the backend, store and trail) of the bounds a host test cannot reach cheaply, plus the real store, reaper and table rules.</summary>
public sealed class BrokerProbeServiceTests
{
    private sealed class FakeTestReader : IProbeTestReader
    {
        public ProbeTestSnapshot? Snapshot { get; set; }

        public Task<ProbeTestSnapshot?> FindAsync(Guid testId) => Task.FromResult(Snapshot is { } s && s.TestId == testId ? s : null);
    }

    private static (ProbeCredentialBrokerService Service, FakeSecretBackend Backend, FakeLeaseStore Store, FakeBrokerAuditTrail Trail, FakeTestReader Tests, TenantId Tenant, Guid TestId) Build(CredentialBrokerPolicyOptions options, int? quotaMax = 100, int runCount = 0)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var testId = Guid.NewGuid();
        var reader = new FakeTestReader { Snapshot = new ProbeTestSnapshot(testId, tenant.Value, "Running", "Active", "HttpApi", "probe-key") };
        var backend = new FakeSecretBackend();
        var store = new FakeLeaseStore();
        var quota = new FakeTenantCredentialQuotaReader();
        quota.SetStatus(tenant, new TenantCredentialQuotaStatus(quotaMax, runCount));
        var trail = new FakeBrokerAuditTrail();
        var service = new ProbeCredentialBrokerService(reader, backend, store, quota, trail, options, TimeProvider.System, NullLogger<ProbeCredentialBrokerService>.Instance);
        return (service, backend, store, trail, reader, tenant, testId);
    }

    /// <summary>The TTL is the probe maximum (default 60 s) and never above the Broker maximum, whatever the options say.</summary>
    [Fact]
    public async Task Ttl_IsTheProbeMaximum_ClampedToTheBrokerMaximum()
    {
        var (service, backend, store, _, _, tenant, testId) = Build(new CredentialBrokerPolicyOptions());
        var lease = await service.RequestProbeAsync(new ProbeRequest(testId, new BrokerCaller("agent-runner", tenant)));
        Assert.Equal(TimeSpan.FromSeconds(60), lease.ExpiresAt - lease.IssuedAt);
        Assert.Equal(new CredentialScope("HttpApi", "probe-key"), lease.Scope);
        Assert.Equal(testId, Assert.Single(store.Records).ConnectionTestId);
        Assert.Null(Assert.Single(store.Records).RunId);

        var (clamped, _, _, _, _, tenant2, testId2) = Build(new CredentialBrokerPolicyOptions { ProbeMaxTtl = TimeSpan.FromMinutes(30), MaxTtl = TimeSpan.FromMinutes(5) });
        var longLease = await clamped.RequestProbeAsync(new ProbeRequest(testId2, new BrokerCaller("agent-runner", tenant2)));
        Assert.Equal(TimeSpan.FromMinutes(5), longLease.ExpiresAt - longLease.IssuedAt);

        var (overGranted, over, _, _, _, tenant3, testId3) = Build(new CredentialBrokerPolicyOptions());
        over.OverGrantLifetime = TimeSpan.FromHours(3);
        var shortened = await overGranted.RequestProbeAsync(new ProbeRequest(testId3, new BrokerCaller("agent-runner", tenant3)));
        Assert.Equal(TimeSpan.FromSeconds(60), shortened.ExpiresAt - shortened.IssuedAt);
        _ = backend;
    }

    /// <summary>CC-F02 at the service level: a Draft (or any non-Active) revision is denied exactly like an unknown test, nothing is issued and a denial is audited.</summary>
    [Theory]
    [InlineData("Draft")]
    [InlineData("Superseded")]
    public async Task NonActiveRevision_IsDenied_AndNothingIsIssued(string revisionStatus)
    {
        var (service, backend, store, trail, reader, tenant, testId) = Build(new CredentialBrokerPolicyOptions());
        reader.Snapshot = new ProbeTestSnapshot(testId, tenant.Value, "Running", revisionStatus, "HttpApi", "probe-key");

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => service.RequestProbeAsync(new ProbeRequest(testId, new BrokerCaller("agent-runner", tenant))));

        Assert.Equal(CredentialDenyReason.ProbeNotAvailable, denied.Reason);
        Assert.Equal(0, backend.IssueCallCount);
        Assert.Empty(store.Records);
        Assert.Contains(trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeDenied && e.Entry.ReasonCode == "ProbeNotAvailable");
    }

    /// <summary>The per-tenant hourly probe cap denies once it is reached, whatever the lease quota.</summary>
    [Fact]
    public async Task ProbeCap_DeniesPastTheLimit()
    {
        var (service, backend, store, trail, reader, tenant, testId) = Build(new CredentialBrokerPolicyOptions { ProbeMaxPerTenantPerHour = 1 });
        var caller = new BrokerCaller("agent-runner", tenant);
        await service.RequestProbeAsync(new ProbeRequest(testId, caller));
        var second = Guid.NewGuid();
        reader.Snapshot = new ProbeTestSnapshot(second, tenant.Value, "Running", "Active", "HttpApi", "probe-key");

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => service.RequestProbeAsync(new ProbeRequest(second, caller)));

        Assert.Equal(CredentialDenyReason.ProbeCapExceeded, denied.Reason);
        Assert.Equal(1, backend.IssueCallCount);
        Assert.Single(store.Records);
        Assert.Contains(trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeDenied && e.Entry.ReasonCode == "ProbeCapExceeded" && e.Entry.ConnectionTestId == second);
    }

    /// <summary>Run grants and probe leases share the hourly quota: run usage alone can exhaust it for probes.</summary>
    [Fact]
    public async Task Quota_CountsRunGrantsToo()
    {
        var (service, backend, _, _, _, tenant, testId) = Build(new CredentialBrokerPolicyOptions(), quotaMax: 5, runCount: 5);

        var denied = await Assert.ThrowsAsync<CredentialDeniedException>(() => service.RequestProbeAsync(new ProbeRequest(testId, new BrokerCaller("agent-runner", tenant))));

        Assert.Equal(CredentialDenyReason.QuotaExceeded, denied.Reason);
        Assert.Equal(0, backend.IssueCallCount);
    }

    /// <summary>A grant whose required audit write fails revokes the backend lease and marks the record revoked; the audit entry of the grant is REQUIRED.</summary>
    [Fact]
    public async Task RequiredAuditFailure_RevokesTheBackendLease()
    {
        var (service, backend, store, trail, _, tenant, testId) = Build(new CredentialBrokerPolicyOptions());
        trail.FailRequired = true;

        await Assert.ThrowsAsync<CredentialIssuanceFailedException>(() => service.RequestProbeAsync(new ProbeRequest(testId, new BrokerCaller("agent-runner", tenant))));

        Assert.Single(backend.Revoked);
        Assert.NotNull(Assert.Single(store.Records).RevokedAt);
        Assert.Contains(trail.Entries, e => e.Entry.Kind == BrokerAuditKind.ProbeFailed && e.Entry.ReasonCode == "AuditWriteFailed");
    }

    private static CredentialBrokerDbContext Context() =>
        new(new DbContextOptionsBuilder<CredentialBrokerDbContext>().UseSqlServer(TestDatabase.ConnectionString()).Options);

    /// <summary>A lease store whose expiry listing returns one lease only; everything else is the real store.</summary>
    private sealed class OnlyThisLease : ILeaseStore
    {
        private readonly ILeaseStore _inner;
        private readonly Guid _leaseId;

        public OnlyThisLease(ILeaseStore inner, Guid leaseId)
        {
            _inner = inner;
            _leaseId = leaseId;
        }

        public Task AddAsync(LeaseRecord record) => _inner.AddAsync(record);

        public Task<LeaseRecord?> FindAsync(Guid leaseId) => _inner.FindAsync(leaseId);

        public Task MarkRevokedAsync(Guid leaseId, DateTimeOffset revokedAt) => _inner.MarkRevokedAsync(leaseId, revokedAt);

        public async Task<IReadOnlyList<LeaseRecord>> ListExpiredUnrevokedAsync(DateTimeOffset expiredBefore, int batchSize) =>
            (await _inner.ListExpiredUnrevokedAsync(expiredBefore, 100_000).ConfigureAwait(false)).Where(r => r.LeaseId == _leaseId).ToList();

        public Task RecordReapFailureAsync(Guid leaseId, DateTimeOffset nextAttemptAt) => _inner.RecordReapFailureAsync(leaseId, nextAttemptAt);

        public Task<bool> HasOutstandingProbeLeaseAsync(Guid connectionTestId) => _inner.HasOutstandingProbeLeaseAsync(connectionTestId);

        public Task<int> CountProbeLeasesAsync(TenantId tenantId, DateTimeOffset windowStart) => _inner.CountProbeLeasesAsync(tenantId, windowStart);
    }

    /// <summary>The reaper closes an expired, never-revoked run-less record (no run id anywhere, no legacy audit row) and reports it in the platform audit with the test id.</summary>
    [Fact]
    public async Task Reaper_ClosesExpiredRunlessRecords()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running");
        var testId = await ProbeTestData.SeedTestAsync(run.TenantId);
        await using var db = Context();
        var store = new EfLeaseStore(db);
        // Deterministic under parallel test classes: the record expires in ten minutes (no other test's real-time sweep touches it), the reaper under test runs
        // at +11 minutes and sees ONLY this record (the wrapper filters the listing), so no other lease of the shared table is closed.
        var issued = DateTimeOffset.UtcNow;
        var expires = issued.AddMinutes(10);
        var record = new LeaseRecord(Guid.NewGuid(), null, new TenantId(run.TenantId), ProbeTestData.Scope, "probe-backend-lease", "agent-runner", issued, expires, null, testId);
        await store.AddAsync(record);
        var backend = new FakeSecretBackend();
        var trail = new FakeBrokerAuditTrail();
        var reaper = new LeaseReaperService(new OnlyThisLease(store, record.LeaseId), backend, new EfCredentialAuditLogger(db), trail, new ManualTimeProvider(expires.AddMinutes(1)), NullLogger<LeaseReaperService>.Instance);

        var closed = await reaper.ReapExpiredAsync(5_000);

        Assert.Equal(1, closed);
        Assert.NotNull(Assert.Single(await ProbeTestData.LeasesAsync(testId)).RevokedAt);
        Assert.Contains(backend.Revoked, l => l.LeaseId == record.LeaseId && l.RunId is null);
        Assert.Contains(trail.Entries, e => e.Entry.Kind == BrokerAuditKind.LeaseReaped && e.Entry.LeaseId == record.LeaseId && e.Entry.ConnectionTestId == testId && e.Entry.RunId is null);
    }

    /// <summary>The real store answers the outstanding-lease and the hourly-count questions.</summary>
    [Fact]
    public async Task Store_AnswersOutstandingAndCount()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running");
        var testId = await ProbeTestData.SeedTestAsync(run.TenantId);
        await using var db = Context();
        var store = new EfLeaseStore(db);
        var tenant = new TenantId(run.TenantId);
        Assert.False(await store.HasOutstandingProbeLeaseAsync(testId));
        var now = DateTimeOffset.UtcNow;
        var record = new LeaseRecord(Guid.NewGuid(), null, tenant, ProbeTestData.Scope, "b", "agent-runner", now, now.AddMinutes(1), null, testId);
        await store.AddAsync(record);

        Assert.True(await store.HasOutstandingProbeLeaseAsync(testId));
        Assert.Equal(1, await store.CountProbeLeasesAsync(tenant, now.AddHours(-1)));
        Assert.Equal(0, await store.CountProbeLeasesAsync(tenant, now.AddMinutes(5)));
        await store.MarkRevokedAsync(record.LeaseId, now);
        Assert.False(await store.HasOutstandingProbeLeaseAsync(testId));
        Assert.Equal(1, await store.CountProbeLeasesAsync(tenant, now.AddHours(-1)));
    }

    private static async Task<int?> SqlErrorAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        try
        {
            await command.ExecuteNonQueryAsync();
            return null;
        }
        catch (SqlException ex)
        {
            return ex.Number;
        }
    }

    /// <summary>Migration 0051: exactly one of RunId and ConnectionTestId (both, or neither, is refused), and at most one UNREVOKED probe lease per test.</summary>
    [Fact]
    public async Task Table_RequiresExactlyOneOwner_AndOneOpenProbeLeasePerTest()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running");
        const string insert = "INSERT INTO security.CredentialLeases (LeaseId, RunId, TenantId, TargetType, ScopeName, BackendLeaseId, IssuedToClientId, IssuedAt, ExpiresAt, ConnectionTestId) VALUES (@L, @R, @T, N'HttpApi', N's', N'b', N'agent-runner', SYSUTCDATETIME(), DATEADD(MINUTE, 1, SYSUTCDATETIME()), @X);";
        var test = Guid.NewGuid();

        Assert.Equal(547, await SqlErrorAsync(insert, ("@L", Guid.NewGuid()), ("@R", DBNull.Value), ("@T", run.TenantId), ("@X", DBNull.Value)));
        Assert.Equal(547, await SqlErrorAsync(insert, ("@L", Guid.NewGuid()), ("@R", run.RunId), ("@T", run.TenantId), ("@X", test)));
        Assert.Null(await SqlErrorAsync(insert, ("@L", Guid.NewGuid()), ("@R", run.RunId), ("@T", run.TenantId), ("@X", DBNull.Value)));
        Assert.Null(await SqlErrorAsync(insert, ("@L", Guid.NewGuid()), ("@R", DBNull.Value), ("@T", run.TenantId), ("@X", test)));
        Assert.Contains(await SqlErrorAsync(insert, ("@L", Guid.NewGuid()), ("@R", DBNull.Value), ("@T", run.TenantId), ("@X", test)), new int?[] { 2601, 2627 });
    }

    /// <summary>Migration 0051 keeps the append-only model: the application role may set RevokedAt only (not ConnectionTestId, RunId, scope or tenant) and may not delete.</summary>
    [Fact]
    public async Task ApplicationRole_CanStillOnlySetRevokedAt_OnAProbeLease()
    {
        var run = await BrokerTestData.SeedRunAsync(500, "Running");
        var testId = await ProbeTestData.SeedTestAsync(run.TenantId);
        await using var db = Context();
        var store = new EfLeaseStore(db);
        var now = DateTimeOffset.UtcNow;
        var record = new LeaseRecord(Guid.NewGuid(), null, new TenantId(run.TenantId), ProbeTestData.Scope, "b", "agent-runner", now, now.AddMinutes(1), null, testId);
        await store.AddAsync(record);

        await using var connection = await BrokerTestData.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            EXECUTE AS USER = 'app_user';
            BEGIN TRY UPDATE security.CredentialLeases SET ConnectionTestId = NEWID() WHERE LeaseId = @L; SELECT 'test-ok'; END TRY BEGIN CATCH SELECT 'test-denied'; END CATCH;
            BEGIN TRY UPDATE security.CredentialLeases SET RunId = @R WHERE LeaseId = @L; SELECT 'run-ok'; END TRY BEGIN CATCH SELECT 'run-denied'; END CATCH;
            BEGIN TRY DELETE FROM security.CredentialLeases WHERE LeaseId = @L; SELECT 'delete-ok'; END TRY BEGIN CATCH SELECT 'delete-denied'; END CATCH;
            BEGIN TRY UPDATE security.CredentialLeases SET RevokedAt = SYSUTCDATETIME() WHERE LeaseId = @L; SELECT 'revoked-ok'; END TRY BEGIN CATCH SELECT 'revoked-denied'; END CATCH;
            REVERT;";
        command.Parameters.AddWithValue("@L", record.LeaseId);
        command.Parameters.AddWithValue("@R", run.RunId);
        var results = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            do
            {
                while (await reader.ReadAsync())
                {
                    results.Add(reader.GetString(0));
                }
            }
            while (await reader.NextResultAsync());
        }

        Assert.Equal(new[] { "test-denied", "run-denied", "delete-denied", "revoked-ok" }, results);
    }
}
