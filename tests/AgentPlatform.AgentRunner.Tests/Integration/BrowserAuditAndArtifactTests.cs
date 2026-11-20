// File: BrowserAuditAndArtifactTests.cs
// build-browser-engine part 2, two Runner-side controls.
//   BE-C56  BrowserAuditTests.EveryEventWrittenWithAllowedAttributes: the Runner's real audit composition (AddPlatformAuditing + AddRunnerAuditing) against the test database. One call per
//           event of IBrowserSessionAudit writes a row of the expected type, outcome, tenant, run and node with ONLY the allow-listed attributes; the catalog accepts every type; no row holds
//           a value, a URL path or query, a selector, a lease id, a vault path or a key id; a REQUIRED event fails loudly when the catalog refuses it (a secret-shaped scope name), and a
//           best-effort one is swallowed.
//   BE-C35  ReadArtifactToolTests.BinaryArtifactsRefused: read_artifact refuses screenshots, traces and files (every content type but application/json) before a byte is decrypted.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Sessions;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The Browser engine's audit events through the real Runner composition.</summary>
public sealed class BrowserAuditTests
{
    /// <summary>Builds the Runner audit composition (AddPlatformAuditing and AddRunnerAuditing) over the test database.</summary>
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

    /// <summary>Reads the browser audit rows of a run in sequence order.</summary>
    private static async Task<List<Dictionary<string, object?>>> RowsAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT * FROM audit.AuditEvents WHERE RunId = @r AND EventType LIKE 'browser.%' ORDER BY Sequence", connection);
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

    /// <summary>BE-C56: every event is written with its type, outcome and typed columns and only allow-listed attributes; nothing sensitive is in any row.</summary>
    [Fact]
    public async Task EveryEventWrittenWithAllowedAttributes()
    {
        await using var provider = Build();
        var audit = provider.GetRequiredService<IBrowserSessionAudit>();
        Assert.Equal("RunnerBrowserAudit", audit.GetType().Name);
        var (tenant, project, run, connection, revision) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var context = new BrowserAuditContext(tenant, project, run, "node-9", connection, revision);

        await audit.OpenedAsync(new BrowserSessionOpened(tenant, project, run, "node-9", connection, revision, "bs_AbCdE", BrowserSessionMode.PerRun), default);
        await audit.SecureTextUsedAsync(context, "portal-login", new SecureTextFacts("allowed.test", "password", 0), default);
        await audit.SecureTextRefusedAsync(context, "portal-login", "other.test", "SECURE_TEXT_HOST_NOT_ALLOWED");
        await audit.FileUploadedAsync(context, 2, 13, "allowed.test", default);
        await audit.DownloadStoredAsync(context, Guid.NewGuid(), 1234, "allowed.test", null);
        await audit.DownloadStoredAsync(context, null, 17_000_000, "allowed.test", "DOWNLOAD_TOO_LARGE");
        await audit.OutboundRefusedAsync(new BrowserOutboundRefusal(context, "bs_AbCdE", "blocked.test", "HOST_NOT_ALLOWED"));
        await audit.ClosedAsync(new BrowserSessionClosed(tenant, project, run, connection, "bs_AbCdE", "runEnd", 4200, 2, 1));
        await provider.GetRequiredService<AgentPlatform.Audit.Application.IAuditCoalescingWriter>().FlushAsync();

        var rows = await RowsAsync(run);
        var byType = rows.GroupBy(r => (string)r["EventType"]!).ToDictionary(g => g.Key, g => g.ToList());
        Assert.Equal(new[] { "browser.download.stored", "browser.file.uploaded", "browser.outbound.refused", "browser.secure-text.refused", "browser.secure-text.used", "browser.session.closed", "browser.session.opened" }, byType.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.All(rows, r => Assert.Equal(("browser", tenant, "agent-runner"), ((string?)r["Category"], (Guid?)r["TenantId"], (string?)r["ClientId"])));
        Assert.Equal("Granted", (string?)byType["browser.session.opened"][0]["Outcome"]);
        Assert.Equal("Denied", (string?)byType["browser.secure-text.refused"][0]["Outcome"]);
        Assert.Equal("SECURE_TEXT_HOST_NOT_ALLOWED", (string?)byType["browser.secure-text.refused"][0]["ReasonCode"]);
        Assert.Equal(new[] { "Denied", "Granted" }, byType["browser.download.stored"].Select(r => (string)r["Outcome"]!).OrderBy(o => o, StringComparer.Ordinal).ToArray());
        Assert.Equal("portal-login", (string?)byType["browser.secure-text.used"][0]["ScopeName"]);
        Assert.Equal((Guid?)project, (Guid?)byType["browser.session.opened"][0]["ProjectId"]);
        Assert.Equal((Guid?)project, (Guid?)byType["browser.session.closed"][0]["ProjectId"]); // S10: the close record names the project of the binding
        Assert.Contains("\"fieldKind\":\"password\"", (string)byType["browser.secure-text.used"][0]["Attributes"]!, StringComparison.Ordinal);

        var text = string.Join('\n', rows.Select(r => r["Attributes"] + "|" + r["ScopeName"] + "|" + r["ReasonCode"]));
        foreach (var forbidden in new[] { "?q=", "/login", "#pw", "lease", "secret", "vault", "kid" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.All(rows.Where(r => r["LeaseId"] is not null), r => Assert.Fail("no browser event carries a lease id"));
    }

    /// <summary>BE-C21: a REQUIRED event the catalog refuses (a secret-shaped scope name) fails loudly, so nothing is typed; a best-effort event is swallowed.</summary>
    [Fact]
    public async Task RequiredEventFailsLoudlyAndBestEffortIsSwallowed()
    {
        await using var provider = Build();
        var audit = provider.GetRequiredService<IBrowserSessionAudit>();
        var run = Guid.NewGuid();
        var context = new BrowserAuditContext(Guid.NewGuid(), Guid.NewGuid(), run, "node-1", Guid.NewGuid(), Guid.NewGuid());
        var shaped = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";

        await Assert.ThrowsAnyAsync<Exception>(() => audit.SecureTextUsedAsync(context, shaped, new SecureTextFacts("allowed.test", "password", 0), default));
        await audit.SecureTextRefusedAsync(context, shaped, "allowed.test", "SECURE_TEXT_HOST_NOT_ALLOWED"); // best effort: no throw

        Assert.Empty(await RowsAsync(run));
    }
}

/// <summary>read_artifact on non-JSON artifacts.</summary>
public sealed class ReadArtifactToolTests
{
    private sealed class FakeReader : IArtifactContentReader
    {
        private readonly ArtifactMetadata _metadata;

        /// <summary>Creates the reader over the one artifact it will find.</summary>
        public FakeReader(ArtifactMetadata metadata) => _metadata = metadata;

        public int Reads { get; private set; }

        /// <summary>Returns the fake's one artifact whatever was asked for.</summary>
        public Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken) => Task.FromResult<ArtifactMetadata?>(_metadata);

        /// <summary>Counts the read and returns a fixed JSON result document.</summary>
        public Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(System.Text.Encoding.UTF8.GetBytes("{\"columns\":[],\"records\":[],\"truncated\":false}"));
        }
    }

    private sealed class FakeAttribution : IRunAttributionReader
    {
        private readonly Guid _project;

        /// <summary>Creates the attribution reader over the project every run belongs to.</summary>
        public FakeAttribution(Guid project) => _project = project;

        /// <summary>Answers the fixed project for every run.</summary>
        public Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken) => Task.FromResult(new RunAttribution(_project, null));
    }

    /// <summary>BE-C35: a screenshot, a trace and a file are refused before a byte is read; a result document still reads.</summary>
    [Theory]
    [InlineData("image/png", false)]
    [InlineData("image/jpeg", false)]
    [InlineData("application/zip", false)]
    [InlineData("application/octet-stream", false)]
    [InlineData("application/json", true)]
    public async Task BinaryArtifactsRefused(string contentType, bool readable)
    {
        var (tenant, project, run, id) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var now = DateTime.UtcNow;
        var metadata = new ArtifactMetadata(id, tenant, project, run, Guid.NewGuid(), null, "Committed", 10, 0, now, now.AddDays(1), now.AddDays(1), null, contentType);
        var reader = new FakeReader(metadata);
        var tool = new ReadArtifactTool(reader, new FakeAttribution(project), NullLogger.Instance);

        var outcome = await tool.ReadAsync(tenant, run, "{\"artifactId\":\"" + id.ToString("D") + "\"}", default);

        Assert.Equal(readable ? 1 : 0, reader.Reads);
        Assert.Equal(readable, !outcome.Json.Contains("artifact_not_readable", StringComparison.Ordinal));
    }
}
