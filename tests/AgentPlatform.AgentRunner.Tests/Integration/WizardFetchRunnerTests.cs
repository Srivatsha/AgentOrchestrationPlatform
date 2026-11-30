// File: WizardFetchRunnerTests.cs
// Controls W15 and W16 of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.4), in the Runner, end to end with the REAL worker, the REAL
// outbound policy and HTTP engine client, the REAL SQL rows (connectors.ConnectionTests and connectors.SpecImportJobs of migration 0054), and a loopback upstream:
//   Owner decision 2026-11-20 (build-destination-simplification): there is no host allow-list any more; the outbound rules are the fixed protections (no metadata or link-local
//   address anywhere, loopback only in Development, never the platform's own endpoints). An unknown host is refused by nothing but its own DNS answer.
//   SampleRequestRunnerTests (W15): the sample request obeys the outbound rules: a metadata literal and a name resolving to loopback outside Development are refused with nothing sent; EVERY redirect, the same
//     host included, is REDIRECT_NOT_FOLLOWED and the other server sees nothing; the PROPOSAL holds structure only (no value of the URL or of the response); the request path is cleared
//     when the row completes; the credential travels ONLY to a SUBMITTED Draft's own destination, or to a Draft at exactly a destination the scope is already approved for (Option 2; otherwise the sample runs without it and the API's own 401 gives a proposal with no
//     response shape); the finished fetch is audited with the host only.
//   SpecImportByUrlTests (W16): import by URL is fetched BY THE RUNNER only, under the fixed protections, with NO credential header ever (even when the job names a connection that
//     has a credential), refusing redirects, anything over 2 MiB, wrong content types and signed links; it writes only the importer's proposal (never the raw document), clears the URL
//     when it finishes, and the Platform API then creates the Draft AS THE REQUESTER.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using AgentPlatform.AgentToolkit.Infrastructure.Security;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.Integration.HostBindingSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The sample request in the Runner.</summary>
[Collection("ConnectionTestWorkers")]
public sealed class SampleRequestRunnerTests
{
    private const string Key = "sample-key-8a31c0de92f4";
    private const string VendorsBody = "{\"vendors\":[{\"id\":7,\"name\":\"MARKER-VENDOR-NAME\"}],\"total\":1}";
    private static readonly object HeaderAuth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };

    /// <summary>Registers the real platform audit components for the Runner on the test database.</summary>
    private static Action<IServiceCollection> RealAudit() => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
    };

    /// <summary>Adds a connection with a Draft revision at the given base URL.</summary>
    private static async Task<(Guid ConnectionId, Guid RevisionId)> AddDraftAsync(DefinitionRig rig, string baseUrl)
    {
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", rig.World.TenantId), ("@D", rig.DefinitionId), ("@N", FixedTestData.UniqueName("sr")), ("@U", rig.Maker));
        await ExecAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, MaxRecordsPerCall, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', @B, 1000, @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", rig.World.TenantId), ("@B", baseUrl), ("@A", rig.Maker));
        return (connectionId, revisionId);
    }

    /// <summary>Requests a sample request through the store, claims exactly that row and completes it; returns the test id.</summary>
    private static async Task<Guid> RunSampleAsync(DefinitionRig rig, Guid connectionId, Guid revisionId, string path)
    {
        var store = new SqlConnectionStore(SqlTestSupport.ConnectionString);
        var testId = (await store.InsertTestAsync(rig.World.TenantId, rig.Checker, connectionId, revisionId, new ConnectionTestSpec("SampleRequest", "GET", path), default)).TestId;
        var worker = rig.Provider.GetRequiredService<ConnectionTestWorker>();
        var claim = await worker.ClaimAsync(default, rig.World.TenantId);
        Assert.Equal(testId, claim!.TestId);
        await worker.CompleteAsync(claim, default);
        return testId;
    }

    /// <summary>Reads a sample test row's status, result code, credential mode, proposal and remaining path.</summary>
    private static async Task<(string Status, string? Code, string? Mode, string? Proposal, string? Path)> ResultAsync(Guid testId)
    {
        var row = Assert.Single(await RowsAsync("SELECT Status, ResultCode, CredentialMode, ProposalJson, RequestPath FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId)));
        var parts = row.Split('|');
        string? Nullable(string text) => text == "null" ? null : text;
        return (parts[0], Nullable(parts[1]), Nullable(parts[2]), Nullable(string.Join('|', parts[3..^2])), Nullable(parts[^2]));
    }

    /// <summary>W15: the proposal holds structure only: a path TEMPLATE, parameter names and types, a schema of types. No value of the URL or the response is in it, the row says OK, and the request path is cleared when the row completes.</summary>
    [Fact]
    public async Task ProposalHoldsNoValues_AndTheRequestPathIsCleared()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", VendorsBody), replace: RealAudit(), lockIsolation: true);
        var (connectionId, revisionId) = await AddDraftAsync(rig, rig.Server.Origin + "/v1");

        var testId = await RunSampleAsync(rig, connectionId, revisionId, "/vendors/12345?page=2&q=MARKER-QUERY-VALUE");

        var result = await ResultAsync(testId);
        Assert.Equal(("Completed", "OK", "NotNeeded"), (result.Status, result.Code, result.Mode));
        Assert.Null(result.Path);
        var proposal = JsonDocument.Parse(result.Proposal!).RootElement;
        Assert.Equal("/vendors/{p1}", proposal.GetProperty("path").GetString());
        Assert.Equal("integer", proposal.GetProperty("pathParameters")[0].GetProperty("type").GetString());
        Assert.Equal(new[] { "page", "q" }, proposal.GetProperty("queryParameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToArray());
        Assert.Equal("array", proposal.GetProperty("responseSchema").GetProperty("properties").GetProperty("vendors").GetProperty("type").GetString());
        var everything = string.Join("\n", await RowsAsync("SELECT * FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))) + string.Join("\n", rig.Logs.Lines);
        foreach (var marker in new[] { "MARKER-VENDOR-NAME", "MARKER-QUERY-VALUE", "12345" })
        {
            Assert.DoesNotContain(marker, everything, StringComparison.Ordinal);
        }

        Assert.Equal("/v1/vendors/12345?page=2&q=MARKER-QUERY-VALUE", Assert.Single(rig.Server.Requests).PathAndQuery);
        var audit = Assert.Single(await RowsAsync(
            "SELECT Outcome, ReasonCode, JSON_VALUE(Attributes, '$.kind'), JSON_VALUE(Attributes, '$.host'), JSON_VALUE(Attributes, '$.credentialUsed'), JSON_VALUE(Attributes, '$.bytesRead') FROM audit.AuditEvents WHERE EventType = N'runner.connector.fetch-completed' AND JSON_VALUE(Attributes, '$.jobId') = @I",
            ("@I", testId.ToString("D"))));
        Assert.StartsWith("Granted|null|SampleRequest|localhost:" + rig.Server.Port + "|false|", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("vendors", audit, StringComparison.Ordinal);
    }

    /// <summary>
    /// W15 under the fixed protections (owner decision 2026-11-20): a cloud metadata literal is refused PRIVATE_ADDRESS; a host that is on no list is NOT refused by a list any more
    /// (never HOST_NOT_ALLOWED) and fails only on its own DNS answer (a reserved .test name does not resolve; a hijacking resolver's public answer is refused by this rig's
    /// loopback-only classifier). NOTHING is sent and no proposal is written.
    /// </summary>
    [Fact]
    public async Task MetadataLiteral_IsRefused_AndNoListRefusesAnUnknownHost()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", VendorsBody), lockIsolation: true);
        var unknownHost = await AddDraftAsync(rig, $"http://not-allowed.example.test:{rig.Server.Port}/v1");
        var metadataLiteral = await AddDraftAsync(rig, $"http://169.254.169.254:{rig.Server.Port}/v1");

        var unknownTest = await ResultAsync(await RunSampleAsync(rig, unknownHost.ConnectionId, unknownHost.RevisionId, "/vendors"));
        var metadataTest = await ResultAsync(await RunSampleAsync(rig, metadataLiteral.ConnectionId, metadataLiteral.RevisionId, "/vendors"));

        Assert.Equal("Completed", unknownTest.Status);
        Assert.Contains(unknownTest.Code, new[] { "DNS_FAILED", "PRIVATE_ADDRESS" });
        Assert.Null(unknownTest.Proposal);
        Assert.Equal(("Completed", "PRIVATE_ADDRESS", null), (metadataTest.Status, metadataTest.Code, metadataTest.Proposal));
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>W15: a name that RESOLVES to loopback is refused by the shared outbound policy with the production classifier outside Development (fixed protection D3), nothing is sent.</summary>
    [Fact]
    public async Task HostResolvingToLoopback_OutsideDevelopment_IsRefused()
    {
        await using var rig = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", VendorsBody), replace: s => s.AddSingleton<INetworkAddressClassifier>(new DefaultNetworkAddressClassifier(isDevelopment: false)), lockIsolation: true);
        var (connectionId, revisionId) = await AddDraftAsync(rig, rig.Server.Origin + "/v1");

        var testId = await RunSampleAsync(rig, connectionId, revisionId, "/vendors");

        Assert.Equal(("Completed", "PRIVATE_ADDRESS"), ((await ResultAsync(testId)).Status, (await ResultAsync(testId)).Code));
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>W15 (QA-A04, every redirect status 301, 302, 303, 307, 308): EVERY redirect is refused, the same host included; the other server sees nothing; no proposal is written.</summary>
    /// <param name="status">The redirect status the target answers.</param>
    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Redirect_Refused(int status)
    {
        await using var other = LoopbackServer.Json("{}");
        await using var rig = await CreateAsync((c, _) =>
        {
            c.Response.StatusCode = status;
            c.Response.RedirectLocation = c.Request.RawUrl!.Contains("same", StringComparison.Ordinal) ? "/v1/elsewhere" : other.Origin + "/stolen";
            return Task.CompletedTask;
        }, lockIsolation: true);
        var (connectionId, revisionId) = await AddDraftAsync(rig, rig.Server.Origin + "/v1");

        var sameHost = await RunSampleAsync(rig, connectionId, revisionId, "/same");
        var otherHost = await RunSampleAsync(rig, connectionId, revisionId, "/elsewhere-host");

        Assert.Equal(("REDIRECT_NOT_FOLLOWED", null), ((await ResultAsync(sameHost)).Code, (await ResultAsync(sameHost)).Proposal));
        Assert.Equal(("REDIRECT_NOT_FOLLOWED", null), ((await ResultAsync(otherHost)).Code, (await ResultAsync(otherHost)).Proposal));
        Assert.Empty(other.Requests);
        Assert.Equal(2, rig.Server.Requests.Count); // one request each: the redirects were not followed
    }

    /// <summary>An upstream that answers 200 only when the X-Api-Key header carries the expected key (compared in constant time) and its own 401 otherwise.</summary>
    private static Func<HttpListenerContext, SeenRequest, Task> RequiresKey(string expected) => (context, seen) =>
    {
        var supplied = seen.Headers.TryGetValue("X-Api-Key", out var value) ? value : string.Empty;
        var ok = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        return ok
            ? LoopbackServer.WriteAsync(context, 200, "application/json", VendorsBody)
            : LoopbackServer.WriteAsync(context, 401, "application/problem+json", "{\"title\":\"Unauthorized\",\"status\":401}");
    };

    /// <summary>A rig with a real Broker process that serves the sample key from the Development secret provider.</summary>
    private static async Task<DefinitionRig> CredentialRigAsync(AgentInvokeTestSupport.World world, SecretServingBrokerProcess broker)
    {
        var configure = new Dictionary<string, string?> { ["CredentialBrokerBaseAddress"] = broker.BaseAddress };
        return await CreateAsync(RequiresKey(Key), scope: "invoke", auth: HeaderAuth, useRealSessions: true, basePath: "/api/v1", listPath: "/vendors", configure: configure, replace: RealAudit(), existingWorld: world);
    }

    /// <summary>W15 under the binding rule (supersedes D7's list): a SUBMITTED Draft's sample request (on a fresh, never approved scope) carries the credential to its own destination (the upstream sees the key, the mode is Used and the proposal has a response shape); a Draft that was not submitted, at a destination the scope is not approved for, gets no key, mode HostNotAllowed, and the API's own 401 gives a proposal with the path and parameters but NO response shape.</summary>
    [Fact]
    public async Task CredentialOnlyForASubmittedDraftsOwnDestination()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke-fresh"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var listedRig = await CredentialRigAsync(world, broker);
        var listedDraft = await NewDraftAsync(listedRig, scopeName: world.Scope("invoke-fresh"));
        await SubmitAsync(listedRig, listedDraft);

        var listed = await RunSampleAsync(listedRig, listedRig.ConnectionId, listedDraft, "/vendors?page=1");

        var result = await ResultAsync(listed);
        Assert.Equal(("OK", "Used"), (result.Code, result.Mode));
        Assert.Equal(Key, Assert.Single(listedRig.Server.Requests).Headers["X-Api-Key"]);
        Assert.True(JsonDocument.Parse(result.Proposal!).RootElement.TryGetProperty("responseSchema", out _));

        var otherWorld = world; // same tenant, another scope and another Broker: the scopes are unique to the world, so nothing is shared between the two rigs
        await using var otherBroker = await SecretServingBrokerProcess.StartAsync(otherWorld.TenantId, "HttpApi", otherWorld.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var unlistedRig = await CredentialRigAsync(otherWorld, otherBroker);
        await using var elsewhere = LoopbackServer.Start(RequiresKey(Key));
        var unlistedDraft = await NewDraftAsync(unlistedRig, elsewhere.Origin + "/api/v1"); // not submitted for approval, at a destination the scope is not approved for

        var unlisted = await RunSampleAsync(unlistedRig, unlistedRig.ConnectionId, unlistedDraft, "/vendors?page=1");

        var refused = await ResultAsync(unlisted);
        Assert.Equal(("HTTP_STATUS", "HostNotAllowed"), (refused.Code, refused.Mode));
        Assert.False(Assert.Single(elsewhere.Requests).Headers.ContainsKey("X-Api-Key"));
        Assert.Empty(unlistedRig.Server.Requests);
        var proposal = JsonDocument.Parse(refused.Proposal!).RootElement;
        Assert.Equal("/vendors", proposal.GetProperty("path").GetString());
        Assert.False(proposal.TryGetProperty("responseSchema", out _));
        Assert.Empty(await RowsAsync("SELECT LeaseId FROM security.CredentialLeases WHERE ConnectionTestId = @I", ("@I", unlisted)));
        Assert.DoesNotContain(Key, string.Join("\n", await RowsAsync("SELECT * FROM connectors.ConnectionTests WHERE TestId IN (@A, @B)", ("@A", listed), ("@B", unlisted))), StringComparison.Ordinal);
    }

    /// <summary>Option 2 (owner, 2026-11-25): an UNSUBMITTED Draft at EXACTLY the destination the scope's Active revision is approved for gets the credential for its sample request (the upstream sees the key, the mode is Used, the proposal has a response shape), audited ApprovedDestination with <c>submitted</c> false.</summary>
    [Fact]
    public async Task UnsubmittedDraftAtAnApprovedDestination_GetsTheCredential()
    {
        await using var world = await AgentInvokeTestSupport.CreateIsolatedWorldAsync();
        await using var broker = await SecretServingBrokerProcess.StartAsync(world.TenantId, "HttpApi", world.Scope("invoke"), JsonSerializer.Serialize(new { apiKey = Key }));
        await using var rig = await CredentialRigAsync(world, broker);
        var draft = await NewDraftAsync(rig); // same scope and destination as the Active revision, not submitted

        var testId = await RunSampleAsync(rig, rig.ConnectionId, draft, "/vendors?page=1");

        var result = await ResultAsync(testId);
        Assert.Equal(("OK", "Used"), (result.Code, result.Mode));
        Assert.Equal(Key, Assert.Single(rig.Server.Requests).Headers["X-Api-Key"]);
        Assert.True(JsonDocument.Parse(result.Proposal!).RootElement.TryGetProperty("responseSchema", out _));
        var audit = string.Join("\n", await TestAuditAsync(testId));
        Assert.Contains("broker.probe.granted|Granted|null|Draft|ApprovedDestination|", audit, StringComparison.Ordinal);
        Assert.Equal("false", await ProbeSubmittedFlagAsync(testId));
        Assert.DoesNotContain(Key, string.Join("\n", await RowsAsync("SELECT * FROM connectors.ConnectionTests WHERE TestId = @I", ("@I", testId))), StringComparison.Ordinal);
    }
}

/// <summary>Import by URL in the Runner.</summary>
[Collection("ConnectionTestWorkers")]
public sealed class SpecImportByUrlTests
{
    private const string Doc = "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"Vendors API\",\"version\":\"1.0\"},\"x-internal-note\":\"RAW-DOC-MARKER-EXT\","
        + "\"servers\":[{\"url\":\"https://api.example.test/v1\"}],\"paths\":{\"/vendors\":{\"get\":{\"operationId\":\"listVendors\",\"summary\":\"List vendors\","
        + "\"responses\":{\"200\":{\"description\":\"RAW-DOC-MARKER-RESPONSE\"}}},\"delete\":{\"operationId\":\"dropVendors\",\"responses\":{\"200\":{\"description\":\"gone\"}}}}}}";

    /// <summary>Registers the real platform audit components for the Runner on the test database.</summary>
    private static Action<IServiceCollection> RealAudit() => services =>
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPlatformAuditing(configuration, "AgentRunner", "agent-runner-worker");
        services.AddRunnerAuditing();
    };

    private static async Task<Guid> InsertJobAsync(DefinitionRig rig, string url, string format = "openapi", Guid? connectionId = null, Guid? requestedBy = null, int minutesAgo = 0)
    {
        var jobId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.SpecImportJobs (JobId, TenantId, ConnectionId, RequestedBy, RequestedAt, Format, SourceUrl) VALUES (@J, @T, @C, @U, DATEADD(MINUTE, -@M, SYSUTCDATETIME()), @F, @S);",
            ("@J", jobId), ("@T", rig.World.TenantId), ("@C", connectionId), ("@U", requestedBy ?? rig.Checker), ("@M", minutesAgo), ("@F", format), ("@S", url));
        return jobId;
    }

    /// <summary>Claims and runs one import job and reads its status, code, proposal and remaining URL.</summary>
    private static async Task<(string Status, string? Code, string? Proposal, string? Url)> RunAsync(DefinitionRig rig, Guid jobId)
    {
        var worker = rig.Provider.GetRequiredService<SpecImportWorker>();
        var claim = await worker.ClaimAsync(default, rig.World.TenantId);
        Assert.Equal(jobId, claim!.JobId);
        await worker.CompleteAsync(claim, default);
        var row = Assert.Single(await RowsAsync("SELECT Status, OutcomeCode, ProposalJson, SourceUrl FROM connectors.SpecImportJobs WHERE JobId = @J", ("@J", jobId)));
        var parts = row.Split('|');
        string? Nullable(string text) => text == "null" ? null : text;
        return (parts[0], Nullable(parts[1]), Nullable(string.Join('|', parts[2..^2])), Nullable(parts[^2]));
    }

    /// <summary>A rig whose loopback upstream is the given handler, with the real platform audit unless replaced.</summary>
    private static Task<DefinitionRig> RigAsync(Func<HttpListenerContext, SeenRequest, Task> handler, Action<IServiceCollection>? replace = null, string? scope = null, object? auth = null) =>
        CreateAsync(handler, scope: scope, auth: auth, replace: replace, lockIsolation: true);

    /// <summary>W16: a Pending job is fetched BY THE RUNNER, converted offline and completed with the importer's proposal only (a draft manifest from the readable operations; the DELETE operation is skipped, never kept). The raw document is not stored anywhere and the source URL is cleared.</summary>
    [Fact]
    public async Task SourceUrlCleared_AndNoRawDocumentStored()
    {
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Doc), RealAudit());
        var jobId = await InsertJobAsync(rig, rig.Server.Origin + "/openapi.json?version=2");

        var result = await RunAsync(rig, jobId);

        Assert.Equal(("Completed", "OK"), (result.Status, result.Code));
        Assert.Null(result.Url);
        var proposal = JsonDocument.Parse(result.Proposal!).RootElement;
        var keys = proposal.GetProperty("manifest").GetProperty("operations").EnumerateArray().Select(o => o.GetProperty("key").GetString()).ToArray();
        Assert.Contains(keys, k => k!.Contains("list", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(keys, k => k!.Contains("drop", StringComparison.OrdinalIgnoreCase));
        var stored = string.Join("\n", await RowsAsync("SELECT * FROM connectors.SpecImportJobs WHERE JobId = @J", ("@J", jobId)));
        Assert.DoesNotContain("RAW-DOC-MARKER", stored, StringComparison.Ordinal);
        Assert.DoesNotContain("openapi.json", stored, StringComparison.Ordinal);
        Assert.Equal("/openapi.json?version=2", Assert.Single(rig.Server.Requests).PathAndQuery);
        var audit = Assert.Single(await RowsAsync(
            "SELECT Outcome, ReasonCode, JSON_VALUE(Attributes, '$.kind'), JSON_VALUE(Attributes, '$.host'), JSON_VALUE(Attributes, '$.credentialUsed') FROM audit.AuditEvents WHERE EventType = N'runner.connector.fetch-completed' AND JSON_VALUE(Attributes, '$.jobId') = @I", ("@I", jobId.ToString("D"))));
        Assert.Equal("Granted|null|ImportByUrl|localhost:" + rig.Server.Port + "|false|", audit);
    }

    /// <summary>
    /// W16 under the fixed protections (owner decision 2026-11-20): a host on no list is NOT refused by a list any more (never IMPORT_URL_INVALID for that reason) and fails only on its
    /// own DNS answer (DNS_FAILED for a reserved .test name; PRIVATE_ADDRESS if a hijacking resolver answers, under this rig's loopback-only classifier); nothing is fetched and the URL is cleared.
    /// </summary>
    [Fact]
    public async Task UnknownHost_IsRefusedOnlyByItsOwnDnsAnswer()
    {
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Doc));
        var job = await InsertJobAsync(rig, $"http://not-allowed.example.test:{rig.Server.Port}/openapi.json");

        var result = await RunAsync(rig, job);

        Assert.Equal("Failed", result.Status);
        Assert.Contains(result.Code, new[] { "DNS_FAILED", "PRIVATE_ADDRESS" });
        Assert.Equal((null, null), (result.Proposal, result.Url));
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>W16: a metadata literal is refused by the URL rule (IMPORT_URL_INVALID), and a name that RESOLVES to loopback outside Development is refused by the shared outbound policy with the production classifier (PRIVATE_ADDRESS); nothing is sent.</summary>
    [Fact]
    public async Task MetadataLiteral_AndLoopbackOutsideDevelopment_Refused()
    {
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Doc), s => s.AddSingleton<INetworkAddressClassifier>(new DefaultNetworkAddressClassifier(isDevelopment: false)));
        var literal = await InsertJobAsync(rig, $"http://169.254.169.254:{rig.Server.Port}/openapi.json");
        var literalResult = await RunAsync(rig, literal);
        var resolving = await InsertJobAsync(rig, rig.Server.Origin + "/openapi.json");
        var resolvingResult = await RunAsync(rig, resolving);

        Assert.Equal(("Failed", "IMPORT_URL_INVALID"), (literalResult.Status, literalResult.Code));
        Assert.Equal(("Failed", "PRIVATE_ADDRESS"), (resolvingResult.Status, resolvingResult.Code));
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>W16 (QA-A04, every redirect status 301, 302, 303, 307, 308): EVERY redirect is refused (same host or another); the other server sees nothing.</summary>
    /// <param name="status">The redirect status the target answers.</param>
    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Redirect_Refused(int status)
    {
        await using var other = LoopbackServer.Json(Doc);
        await using var rig = await RigAsync((c, _) =>
        {
            c.Response.StatusCode = status;
            c.Response.RedirectLocation = c.Request.RawUrl!.Contains("same", StringComparison.Ordinal) ? "/openapi.json" : other.Origin + "/openapi.json";
            return Task.CompletedTask;
        });
        var same = await InsertJobAsync(rig, rig.Server.Origin + "/same");
        var sameResult = await RunAsync(rig, same);
        var elsewhere = await InsertJobAsync(rig, rig.Server.Origin + "/go");
        var elsewhereResult = await RunAsync(rig, elsewhere);

        Assert.Equal(("Failed", "REDIRECT_NOT_FOLLOWED", null), (sameResult.Status, sameResult.Code, sameResult.Proposal));
        Assert.Equal(("Failed", "REDIRECT_NOT_FOLLOWED", null), (elsewhereResult.Status, elsewhereResult.Code, elsewhereResult.Proposal));
        Assert.Empty(other.Requests);
        Assert.DoesNotContain(rig.Server.Requests, r => r.PathAndQuery == "/openapi.json");
    }

    /// <summary>W16: a document over 2 MiB is IMPORT_TOO_LARGE, and the Runner stops reading (it never buffers the whole body).</summary>
    [Fact]
    public async Task TooLarge_Refused()
    {
        var big = "{\"a\":\"" + new string('x', 3 * 1024 * 1024) + "\"}";
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", big));
        var job = await InsertJobAsync(rig, rig.Server.Origin + "/big.json");

        var result = await RunAsync(rig, job);

        Assert.Equal(("Failed", "IMPORT_TOO_LARGE", null, null), result);
    }

    /// <summary>W16: only document content types are accepted; HTML and binary are IMPORT_CONTENT_TYPE.</summary>
    [Theory]
    [InlineData("text/html")]
    [InlineData("application/octet-stream")]
    [InlineData("image/png")]
    public async Task WrongContentType_Refused(string contentType)
    {
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, contentType, Doc));
        var job = await InsertJobAsync(rig, rig.Server.Origin + "/spec");

        var result = await RunAsync(rig, job);

        Assert.Equal(("Failed", "IMPORT_CONTENT_TYPE", null, null), result);
    }

    /// <summary>W16: the Runner repeats the signed-link rule (authoritative): a row that bypassed the API with a signature in the URL is refused with IMPORT_URL_SIGNED, nothing is fetched, and the URL is cleared.</summary>
    [Theory]
    [InlineData("?X-Amz-Signature=abc123")]
    [InlineData("?token=abc123")]
    [InlineData("?sig=abc123&se=2030")]
    public async Task SignedUrl_Refused(string query)
    {
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Doc));
        var job = await InsertJobAsync(rig, rig.Server.Origin + "/o.json" + query);

        var result = await RunAsync(rig, job);

        Assert.Equal(("Failed", "IMPORT_URL_SIGNED", null, null), result);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>W16: NO credential header ever: the job names a connection whose revision has a credential scope and whose manifest wants an API key, yet the fetch carries no Authorization, Cookie or API key header, no lease is requested and no session is opened.</summary>
    [Fact]
    public async Task NoCredentialHeaderEver()
    {
        var auth = new { type = "apiKey", placement = new { @in = "header", name = "X-Api-Key" } };
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Doc), scope: "invoke", auth: auth);
        var job = await InsertJobAsync(rig, rig.Server.Origin + "/openapi.json", connectionId: rig.ConnectionId);

        // The tenant is a shared fixed one and already holds other tests' leases: compare the lease ids before and after the run.
        var leasesBefore = (await RowsAsync("SELECT LeaseId FROM security.CredentialLeases WHERE TenantId = @T", ("@T", rig.World.TenantId))).ToHashSet();
        var result = await RunAsync(rig, job);

        Assert.Equal(("Completed", "OK"), (result.Status, result.Code));
        var seen = Assert.Single(rig.Server.Requests);
        foreach (var header in new[] { "Authorization", "Cookie", "X-Api-Key", "Proxy-Authorization" })
        {
            Assert.False(seen.Headers.ContainsKey(header), header);
        }

        Assert.Empty(rig.Sessions.Opens);
        var leasesAfter = await RowsAsync("SELECT LeaseId FROM security.CredentialLeases WHERE TenantId = @T", ("@T", rig.World.TenantId));
        Assert.Empty(leasesAfter.Where(l => !leasesBefore.Contains(l)));
        Assert.DoesNotContain(typeof(SpecImportWorker).GetConstructors().Single().GetParameters(), p => p.ParameterType.Name.Contains("Broker", StringComparison.OrdinalIgnoreCase) || p.ParameterType.Name.Contains("Session", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FixedTenant : ITenantContextAccessor
    {
        public FixedTenant(Guid id) => Current = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(id);

        public AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId Current { get; }
    }

    private sealed class FixedCaller : ICallerContextAccessor
    {
        public FixedCaller(Guid id) => CurrentUserId = id;

        public Guid CurrentUserId { get; }
    }

    private sealed class Allowed : IPermissionChecker
    {
        /// <summary>Grants every permission (the import service is exercised for its fetch behaviour, not for authorization).</summary>
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(true);
    }

    /// <summary>W16: after the Runner completed the job, ACCEPT creates the Draft definition version AS THE REQUESTER (the Platform API fetched nothing), validated by the shared pipeline, and removes the job.</summary>
    [Fact]
    public async Task DraftCreatedAsRequester()
    {
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Doc));
        var job = await InsertJobAsync(rig, rig.Server.Origin + "/openapi.json");
        var completed = await RunAsync(rig, job);
        Assert.Equal("Completed", completed.Status);
        var requests = rig.Server.Requests.Count;

        var guard = new CatalogCallerGuard(new FixedTenant(rig.World.TenantId), new FixedCaller(rig.Checker), new Allowed(), NullLogger<CatalogCallerGuard>.Instance);
        var definitions = new ConnectorDefinitionService(
            new SqlConnectorDefinitionStore(SqlTestSupport.ConnectionString), new SqlRegisteredEngineSource(SqlTestSupport.ConnectionString), new ConnectorManifestValidator(), new ConnectorImporter(), guard, NullLogger<ConnectorDefinitionService>.Instance);
        var service = new SpecImportService(
            new SqlSpecImportStore(SqlTestSupport.ConnectionString), new SqlConnectionStore(SqlTestSupport.ConnectionString), definitions, rig.Provider.GetRequiredService<BaseUrlPolicy>(), guard, NullLogger<SpecImportService>.Instance, null);
        var key = "imp" + Guid.NewGuid().ToString("N")[..10];

        var view = await service.GetAsync(job, default);
        var accepted = await service.AcceptAsync(job, new ImportTarget(null, key, "Imported vendors", "from a link", "http"), default);

        Assert.Equal("Completed", view.Status);
        Assert.NotNull(view.ManifestJson);
        var version = await definitions.GetVersionAsync(accepted.DefinitionVersionId, default);
        Assert.Equal(("Draft", rig.Checker), (version.Status, version.AuthoredBy));
        Assert.Equal(requests, rig.Server.Requests.Count); // accepting fetched nothing
        Assert.Empty(await RowsAsync("SELECT JobId FROM connectors.SpecImportJobs WHERE JobId = @J", ("@J", job)));
        await Assert.ThrowsAsync<AgentPlatform.AgentCatalog.Domain.Exceptions.AgentCatalogNotFoundException>(() => service.GetAsync(job, default));
    }

    /// <summary>W16: a claim older than two minutes is Expired by the sweep and its URL cleared; a row nobody claimed in five minutes too.</summary>
    [Fact]
    public async Task Sweep_ExpiresStaleRows_AndClearsTheUrl()
    {
        await using var rig = await RigAsync((c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Doc));
        var running = await InsertJobAsync(rig, rig.Server.Origin + "/a.json");
        var abandoned = await InsertJobAsync(rig, rig.Server.Origin + "/b.json", requestedBy: rig.Maker, minutesAgo: 6);
        await ExecAsync("UPDATE connectors.SpecImportJobs SET Status = N'Running', ClaimedAt = DATEADD(MINUTE, -3, SYSUTCDATETIME()), ClaimedBy = N'dead' WHERE JobId = @J;", ("@J", running));

        await rig.Provider.GetRequiredService<SpecImportWorker>().SweepAsync(default);

        foreach (var job in new[] { running, abandoned })
        {
            Assert.Equal("Expired|null|", Assert.Single(await RowsAsync("SELECT Status, SourceUrl FROM connectors.SpecImportJobs WHERE JobId = @J", ("@J", job))));
        }
    }
}
