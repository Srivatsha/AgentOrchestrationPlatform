// File: ArtifactRoutesHttpTests.cs
// HTTP tests of the artifact routes (build-connector-framework part 2; controls C2, C47, C48, C49, C50 route side) against the real Platform API host,
// real JWT validation, the real permission handler, the real database personas, a real Local artifact backend, real envelope encryption and the real
// artifact SQL rows. The artifacts themselves are written with the real Runner-side writer (the Platform API cannot write: C49). The key ring is random
// per test process (an environment variable read by the host while it registers services): no key is committed.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the tenant's artifact retention settings (one row per tenant), its artifacts and
// its provider keys are changed and counted; the foreign tenant of the isolation probes is Acme Corp, whose Admin only reads.

using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Services;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.Artifacts.Infrastructure;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>An audit log whose write always fails (C48 fault injection).</summary>
internal sealed class FailingAccessLog : IArtifactAccessLog
{
    /// <inheritdoc/>
    public Task AppendAsync(Guid tenantId, Guid artifactId, Guid userId, string outcome, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("injected audit failure");
}

/// <summary>A read-only backend that always fails as a denied S3 read would (S2 fault injection).</summary>
internal sealed class DeniedArtifactReader : IArtifactReader
{
    /// <inheritdoc/>
    public Task<byte[]?> GetAsync(ArtifactKey key, CancellationToken cancellationToken) =>
        throw new IOException("injected backend failure");
}

/// <summary>Download, metadata and settings routes of artifacts, and the read-only rule of the Platform API.</summary>
public sealed class ArtifactRoutesHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "artifact-routes-" + Guid.NewGuid().ToString("N"));
    private static readonly string KekBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string[] Downloaders = { "Admin", "Project Owner", "Author" };
    private static readonly string[] NotDownloaders = { "Approver", "Viewer", PersonaTenant.None };
    private static readonly string[] Everyone = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };
    private static readonly string[] NoneOnly = { PersonaTenant.None };
    private static readonly string[] AdminOnly = { "Admin" };
    private static readonly string[] NotAdmin = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;

    static ArtifactRoutesHttpTests()
    {
        // The host reads its artifact configuration while it registers services (before test configuration applies): environment variables are read then.
        // Q12: these process-wide variables are set once and deliberately NOT restored. The shared GatewayFactory host is built lazily by whichever test class
        // first needs it and reads them then, so a per-class restore would race with the host that is still running. The values are random per test process
        // (a temp folder and a fresh random key) and committed nowhere; no other class in this project depends on the artifact store being disabled.
        Environment.SetEnvironmentVariable("Artifacts__Backend", "Local");
        Environment.SetEnvironmentVariable("Artifacts__Local__Root", Root);
        Environment.SetEnvironmentVariable("Artifacts__Local__AllowInProduction", "true");
        // build-vault-secrets: the key ring comes from the secrets provider (a loopback Vault), never from configuration; outside Development the
        // host would refuse a key in configuration, and these variables are process-wide.
        AgentPlatform.Tests.Shared.LoopbackVault.Use(("artifacts/kek-ring", AgentPlatform.Tests.Shared.LoopbackVault.RingJson("route-test", KekBase64)));
    }

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Platform API host.</param>
    public ArtifactRoutesHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Holds the fixed Test Settings tenant with one user per persona (the tenant's artifact retention row and its artifacts are read and counted whole).</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _tenant = _held.Tenant;
    }

    /// <summary>Releases the held tenant (artifacts, runs and workflows are purged and the tenant is reset).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>Every artifact route: method, path ({RANDOM} tokens), personas admitted, personas refused (feeds the route-enumeration test).</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/artifacts/{RANDOM}/content", Downloaders, NotDownloaders };
        yield return new object[] { "GET", "/api/v1/artifacts/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/artifacts/settings", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/artifacts/settings", AdminOnly, NotAdmin };
    }

    private static string Fill(string path) => path.Replace("{RANDOM}", Guid.NewGuid().ToString(), StringComparison.Ordinal);

    private async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Fill(path));
        if (method == "PUT")
        {
            request.Content = JsonContent.Create(new ArtifactSettingsHttpDto(30));
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>C6 and C47: no token is 401; a persona without the permission is 403; a persona holding it reaches the controller (404 for a random id, 204/200 for settings).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task PersonaMatrix_NoToken401_Refused403_Admitted(string method, string path, string[] admitted, string[] refused)
    {
        using (var anonymous = await _tenant.ClientAsync(_factory, null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(anonymous, method, path));
        }

        foreach (var persona in refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, method, path));
        }

        foreach (var persona in admitted)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            var status = await SendAsync(client, method, path);
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    private sealed record Seeded(Guid ProjectId, Guid RunId);

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private async Task<Seeded> SeedProjectAndRunAsync(PersonaTenant tenant)
    {
        var projectId = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", projectId), ("@T", tenant.TenantId), ("@N", "proj-" + projectId.ToString("N")), ("@U", tenant.Users["Admin"]));
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@W, @T, @N, @U);", ("@W", workflowId), ("@T", tenant.TenantId), ("@N", "wf-" + workflowId.ToString("N")), ("@U", tenant.Users["Admin"]));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) VALUES (@V, @W, 1, '{}', 0x00, 'Draft', @U);", ("@V", versionId), ("@W", workflowId), ("@U", tenant.Users["Admin"]));
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, 'Running', @D, SYSUTCDATETIME());", ("@R", runId), ("@T", tenant.TenantId), ("@V", versionId), ("@D", "art-route-" + runId.ToString("N")));
        return new Seeded(projectId, runId);
    }

    private static ArtifactWriter Writer() =>
        new(new LocalArtifactStore(Root), new SqlArtifactMetadataStore(TestSupport.ConnectionString),
            KeyRing.Create(new Dictionary<string, string?> { ["route-test"] = KekBase64 }, "route-test"),
            new ArtifactLimits(), TimeProvider.System, NullLogger<ArtifactWriter>.Instance);

    private async Task<Guid> WriteArtifactAsync(PersonaTenant tenant, Seeded seeded, Guid? projectId, string marker = "route-marker")
    {
        var document = Encoding.UTF8.GetBytes("{\"columns\":[],\"records\":[{\"v\":\"" + marker + "\"}],\"truncated\":false}");
        var result = await Writer().WriteAsync(new ArtifactWriteRequest(tenant.TenantId, projectId, seeded.RunId, Guid.NewGuid(), null, 1, document), default);
        return result.ArtifactId ?? throw new InvalidOperationException("The test artifact was not written: " + result.UnavailableCode);
    }

    private async Task AddMemberAsync(Guid projectId, Guid userId, string role) =>
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", _tenant.TenantId), ("@R", role));

    private static async Task<string> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture)!;
    }

    private static async Task<(HttpStatusCode Status, string Type, string Title)> ProblemAsync(HttpResponseMessage response)
    {
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (response.StatusCode, json.TryGetProperty("type", out var t) ? t.GetString()! : string.Empty, json.TryGetProperty("title", out var title) ? title.GetString()! : string.Empty);
    }

    /// <summary>C47: a project member with the permission gets 200, the stored records, and all five fixed headers exactly; the metadata route agrees and exposes no key fields.</summary>
    [Fact]
    public async Task Download_ByMember_Is200_WithTheFixedHeaders()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var id = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId, "MEMBER-MARKER");
        await AddMemberAsync(seeded.ProjectId, _tenant.Users["Author"], "Author");

        using var author = await _tenant.ClientAsync(_factory, "Author");
        var response = await author.GetAsync($"/api/v1/artifacts/{id}/content");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal($"attachment; filename=\"artifact-{id:D}.json\"", response.Content.Headers.ContentDisposition!.ToString().Replace("filename=\"artifact-", "filename=\"artifact-", StringComparison.Ordinal));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("MEMBER-MARKER", body, StringComparison.Ordinal);
        Assert.Equal("Granted", await ScalarAsync("SELECT TOP 1 Outcome FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A AND UserId = @U ORDER BY LogId DESC", ("@A", id), ("@U", _tenant.Users["Author"])));

        var metadata = await author.GetAsync($"/api/v1/artifacts/{id}");
        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        var text = await metadata.Content.ReadAsStringAsync();
        Assert.Equal(1, JsonDocument.Parse(text).RootElement.GetProperty("recordCount").GetInt32());
        Assert.DoesNotContain("kek", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wrapped", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>EI-C40 (ArtifactDownloadTests.IntakeArtifact_AttachmentDispositionNosniff): an email attachment artifact (owned by an intake message, RunId NULL) downloads for a
    /// project member with its canonical sniffed type (application/pdf), still ONLY as an attachment named by the artifact id (never the sender's file name) with nosniff, no-store
    /// and the sandbox policy, and the exact stored bytes; a non-member gets the common 404.</summary>
    [Fact]
    public async Task ArtifactDownloadTests_IntakeArtifact_AttachmentDispositionNosniff()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var admin = _tenant.Users["Admin"];
        var (definition, connection, revision, queue, intake, message) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, CONCAT(N'mb-', LOWER(LEFT(CONVERT(NVARCHAR(36), @D), 8))), N'Mailbox', N'imap', N'Mailbox', N'mail', @U);
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, CONCAT(N'inbox-', LEFT(CONVERT(NVARCHAR(36), @C), 8)), @U);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'mailbox:details', N'Mailbox', N'mailbox-intake', @U);
              INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, CONCAT(N'q-', LEFT(CONVERT(NVARCHAR(36), @Q), 8)));
              INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, Folder, ProcessedAction, TargetKind, TargetQueueId, CreatedBy) VALUES (@I, @T, @P, @C, CONCAT(N'intake-', LEFT(CONVERT(NVARCHAR(36), @I), 8)), N'Stopped', N'INBOX', N'Keyword', N'Queue', @Q, @U);
              INSERT INTO intake.Messages (MessageId, TenantId, ProjectId, IntakeId, UidValidity, Uid, State, ContentSha256, SenderDomain, SizeBytes, PayloadJson, StoredAt) VALUES (@M, @T, @P, @I, 1, 1, N'Stored', REPLICATE('a', 64), N'supplier.example', 10, N'{}', SYSUTCDATETIME());",
            ("@D", definition), ("@C", connection), ("@R", revision), ("@Q", queue), ("@I", intake), ("@M", message), ("@T", _tenant.TenantId), ("@P", seeded.ProjectId), ("@U", admin));
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n% intake download\n%%EOF\n");
        var written = await Writer().WriteAsync(new ArtifactWriteRequest(_tenant.TenantId, seeded.ProjectId, Guid.Empty, Guid.NewGuid(), null, 0, pdf, "application/pdf", message), default);
        var id = written.ArtifactId ?? throw new InvalidOperationException("The intake artifact was not written: " + written.UnavailableCode);
        await AddMemberAsync(seeded.ProjectId, _tenant.Users["Author"], "Author");

        using var author = await _tenant.ClientAsync(_factory, "Author");
        var response = await author.GetAsync($"/api/v1/artifacts/{id}/content");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal($"\"artifact-{id:D}.pdf\"", response.Content.Headers.ContentDisposition.FileName);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(pdf, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("null", await ScalarAsync("SELECT ISNULL(CONVERT(NVARCHAR(36), RunId), N'null') FROM artifacts.Artifacts WHERE ArtifactId = @A;", ("@A", id)));

        using var outsider = await _tenant.ClientAsync(_factory, "Project Owner");
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/v1/artifacts/{id}/content")).StatusCode);
    }

    /// <summary>C47: a Viewer is 403 even as a member; a non-member, a foreign tenant, a random id, a Pending, a Deleted and an expired artifact all answer the same 404; a project-less artifact is Admin only.</summary>
    [Fact]
    public async Task Download_EveryUnreachableCase_IsTheSame404()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var id = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId);
        await AddMemberAsync(seeded.ProjectId, _tenant.Users["Viewer"], "Viewer");

        using var viewer = await _tenant.ClientAsync(_factory, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/artifacts/{id}/content")).StatusCode);

        using var author = await _tenant.ClientAsync(_factory, "Author");
        var nonMember = await ProblemAsync(await author.GetAsync($"/api/v1/artifacts/{id}/content"));
        var random = await ProblemAsync(await author.GetAsync($"/api/v1/artifacts/{Guid.NewGuid()}/content"));
        Assert.Equal(HttpStatusCode.NotFound, random.Status);
        Assert.Equal(random, nonMember);

        var tenantB = await PersonaTenant.CreateOtherAsync(); // Acme Corp: only read by its Admin, nothing is written there
        using var adminB = await tenantB.ClientAsync(_factory, "Admin");
        Assert.Equal(random, await ProblemAsync(await adminB.GetAsync($"/api/v1/artifacts/{id}/content")));
        Assert.Equal(random, await ProblemAsync(await adminB.GetAsync($"/api/v1/artifacts/{id}")));

        var pending = Guid.NewGuid();
        await ExecAsync("INSERT INTO artifacts.Artifacts (ArtifactId, TenantId, ProjectId, RunId, NodeKey, SizeBytes, RecordCount, ExpiresAt) VALUES (@A, @T, @P, @R, NEWID(), 10, 1, DATEADD(DAY, 30, SYSUTCDATETIME()));", ("@A", pending), ("@T", _tenant.TenantId), ("@P", seeded.ProjectId), ("@R", seeded.RunId));
        var deleted = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId);
        await ExecAsync("UPDATE artifacts.Artifacts SET State = N'Deleted', DeletedAt = SYSUTCDATETIME() WHERE ArtifactId = @A;", ("@A", deleted));
        var expired = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId);
        await ExecAsync("UPDATE artifacts.Artifacts SET ExpiresAt = CreatedAt WHERE ArtifactId = @A;", ("@A", expired));
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        foreach (var unreachable in new[] { pending, deleted, expired })
        {
            Assert.Equal(random, await ProblemAsync(await admin.GetAsync($"/api/v1/artifacts/{unreachable}/content")));
            Assert.Equal(random, await ProblemAsync(await admin.GetAsync($"/api/v1/artifacts/{unreachable}")));
        }

        var projectless = await WriteArtifactAsync(_tenant, seeded, null);
        Assert.Equal(random, await ProblemAsync(await author.GetAsync($"/api/v1/artifacts/{projectless}/content")));
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/artifacts/{projectless}/content")).StatusCode);
        Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A AND Outcome = N'Denied' AND UserId = @U", ("@A", projectless), ("@U", _tenant.Users["Author"])));
        Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A AND Outcome = N'Granted' AND UserId = @U", ("@A", projectless), ("@U", _tenant.Users["Admin"])));
    }

    private static readonly byte[] PngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02 };

    private static readonly byte[] ZipBytes = { 0x50, 0x4B, 0x03, 0x04, 0x01, 0x02, 0x03 };

    /// <summary>Writes a binary artifact of a content type through the real writer for a tenant, project and run.</summary>
    private async Task<Guid> WriteBinaryAsync(PersonaTenant tenant, Seeded seeded, Guid? projectId, string contentType, byte[] bytes)
    {
        var result = await Writer().WriteAsync(new ArtifactWriteRequest(tenant.TenantId, projectId, seeded.RunId, Guid.NewGuid(), null, 0, bytes, contentType), default);
        return result.ArtifactId ?? throw new InvalidOperationException("The test artifact was not written: " + result.UnavailableCode);
    }

    /// <summary>BE-C38: an image, a downloaded HTML file and a zip are served as attachments with the stored content type, a file name from the artifact id and the extension, nosniff and the sandbox policy; never inline.</summary>
    [Fact]
    public async Task BinaryArtifactsServedAsAttachment()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
        var png = await WriteBinaryAsync(_tenant, seeded, seeded.ProjectId, ArtifactContentTypes.Png, PngBytes);
        var file = await WriteBinaryAsync(_tenant, seeded, seeded.ProjectId, ArtifactContentTypes.OctetStream, html);
        using var admin = await _tenant.ClientAsync(_factory, "Admin");

        foreach (var (id, type, extension) in new[] { (png, "image/png", "png"), (file, "application/octet-stream", "bin") })
        {
            var response = await admin.GetAsync($"/api/v1/artifacts/{id}/content");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(type, response.Content.Headers.ContentType!.MediaType);
            Assert.StartsWith("attachment", response.Content.Headers.ContentDisposition!.ToString(), StringComparison.Ordinal);
            Assert.Contains($"artifact-{id:D}.{extension}", response.Content.Headers.ContentDisposition!.ToString(), StringComparison.Ordinal);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("sandbox", response.Headers.GetValues("Content-Security-Policy").Single());
        }

        Assert.Equal(html, await (await admin.GetAsync($"/api/v1/artifacts/{file}/content")).Content.ReadAsByteArrayAsync());
    }

    /// <summary>BE-C35: a trace (zip) needs a tenant Admin even for a project member with artifacts.download; everyone else gets the common 404, and a screenshot is still available to the member.</summary>
    [Fact]
    public async Task TraceRequiresAdmin()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var trace = await WriteBinaryAsync(_tenant, seeded, seeded.ProjectId, ArtifactContentTypes.Zip, ZipBytes);
        var shot = await WriteBinaryAsync(_tenant, seeded, seeded.ProjectId, ArtifactContentTypes.Png, PngBytes);
        await AddMemberAsync(seeded.ProjectId, _tenant.Users["Author"], "Author");
        using var author = await _tenant.ClientAsync(_factory, "Author");
        using var admin = await _tenant.ClientAsync(_factory, "Admin");

        var random = await ProblemAsync(await author.GetAsync($"/api/v1/artifacts/{Guid.NewGuid()}/content"));
        Assert.Equal(random, await ProblemAsync(await author.GetAsync($"/api/v1/artifacts/{trace}/content")));
        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"/api/v1/artifacts/{shot}/content")).StatusCode);
        var adminResponse = await admin.GetAsync($"/api/v1/artifacts/{trace}/content");
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
        Assert.Equal("application/zip", adminResponse.Content.Headers.ContentType!.MediaType);
        Assert.Equal(ZipBytes, await adminResponse.Content.ReadAsByteArrayAsync());
    }

    /// <summary>BE-C37: evidence behind project access answers byte-identically for a non-member, another tenant and a random id.</summary>
    [Fact]
    public async Task BrowserEvidenceSame404()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var shot = await WriteBinaryAsync(_tenant, seeded, seeded.ProjectId, ArtifactContentTypes.Png, PngBytes);
        using var author = await _tenant.ClientAsync(_factory, "Author");
        var tenantB = await PersonaTenant.CreateOtherAsync(); // Acme Corp: only read by its Admin, nothing is written there
        using var adminB = await tenantB.ClientAsync(_factory, "Admin");

        var random = await ProblemAsync(await author.GetAsync($"/api/v1/artifacts/{Guid.NewGuid()}/content"));
        Assert.Equal(HttpStatusCode.NotFound, random.Status);
        Assert.Equal(random, await ProblemAsync(await author.GetAsync($"/api/v1/artifacts/{shot}/content"))); // the problem document minus its per-request trace id
        Assert.Equal(random, await ProblemAsync(await adminB.GetAsync($"/api/v1/artifacts/{shot}/content")));
    }

    /// <summary>C38, C47: a tampered ciphertext is a 500 with no body bytes, and the audit shows IntegrityFailed; nothing readable was sent.</summary>
    [Fact]
    public async Task Download_TamperedCiphertext_Is500_WithNoBody()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var id = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId, "TAMPER-MARKER");
        var file = Directory.EnumerateFiles(Root, id.ToString("D") + ".bin", SearchOption.AllDirectories).Single();
        var bytes = await File.ReadAllBytesAsync(file);
        bytes[2] ^= 0x01;
        await File.WriteAllBytesAsync(file, bytes);

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var response = await admin.GetAsync($"/api/v1/artifacts/{id}/content");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("IntegrityFailed", await ScalarAsync("SELECT TOP 1 Outcome FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A ORDER BY LogId DESC", ("@A", id)));
    }

    /// <summary>S2: a backend that fails (not a missing object) is a 500 with no body, never the common 404; the audit row says Unavailable (not IntegrityFailed); with the backend healthy again the same artifact downloads.</summary>
    [Fact]
    public async Task Download_WhenTheBackendFails_Is500_WithNoBody_AndAnUnavailableAuditRow()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var id = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId, "BACKEND-MARKER");
        using var failing = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IArtifactReader, DeniedArtifactReader>()));
        using var failingAdmin = await _tenant.ClientAsync(failing, "Admin");

        var response = await failingAdmin.GetAsync($"/api/v1/artifacts/{id}/content");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("Unavailable", await ScalarAsync("SELECT TOP 1 Outcome FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A ORDER BY LogId DESC", ("@A", id)));

        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/artifacts/{id}/content")).StatusCode);
    }

    /// <summary>C48: when the audit row cannot be written no content is sent (500, empty body).</summary>
    [Fact]
    public async Task Download_WhenTheAuditWriteFails_SendsNoBody()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var id = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId, "AUDIT-MARKER");
        using var failing = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IArtifactAccessLog, FailingAccessLog>()));
        using var admin = await _tenant.ClientAsync(failing, "Admin");

        var response = await admin.GetAsync($"/api/v1/artifacts/{id}/content");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    /// <summary>build-platform-audit (T5, T11): a download writes the REQUIRED platform record first (artifacts.artifact.downloaded with the artifact and project);
    /// when that record cannot be written the answer is 503, no content is sent and no Granted legacy row is written.</summary>
    [Fact]
    public async Task Download_WritesTheRequiredPlatformRecord_AndFailsClosedWithoutIt()
    {
        var seeded = await SeedProjectAndRunAsync(_tenant);
        var id = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId, "PLATFORM-AUDIT-MARKER");
        using (var admin = await _tenant.ClientAsync(_factory, "Admin"))
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/artifacts/{id}/content")).StatusCode);
        }

        var granted = Assert.Single(await AuditRows.QueryAsync("EventType = 'artifacts.artifact.downloaded' AND Attributes LIKE @a", ("@a", "%" + id.ToString() + "%")));
        Assert.Equal(("Granted", (Guid?)seeded.ProjectId), (granted.Outcome, granted.ProjectId));

        var second = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId, "PLATFORM-AUDIT-MARKER-2");
        using var failing = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<AgentPlatform.Audit.Application.IAuditStore>(sp =>
            new SelectivelyFailingAuditStore(ActivatorUtilities.CreateInstance<AgentPlatform.Audit.Infrastructure.SqlAuditStore>(sp), new[] { "artifacts.artifact.downloaded" })))));
        using var failingAdmin = await _tenant.ClientAsync(failing, "Admin");
        var response = await failingAdmin.GetAsync($"/api/v1/artifacts/{second}/content");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain("PLATFORM-AUDIT-MARKER-2", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A AND Outcome = N'Granted'", ("@A", second)));
    }

    /// <summary>
    /// build-platform-audit PA-F03, PA-F12, QA-05: EVERY endpoint declared [Audited(Required = true)], read from the host's EndpointDataSource (not a hand-written
    /// list), answers 503 and applies nothing when its record cannot be written; each failure leaves a deferred Error row AUDIT_WRITE_FAILED of its type.
    /// A Required endpoint without a scenario here fails the test, so a new one cannot skip this proof. llm.project-key.set is among them (QA-05).
    /// </summary>
    [Fact]
    public async Task EveryRequiredEndpoint_Answers503_AndAppliesNothing_WhenItsRecordCannotBeWritten()
    {
        var required = _factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(e => (Endpoint: e, Audited: e.Metadata.GetMetadata<AgentPlatform.Audit.AspNetCore.IAuditedEndpointMetadata>()))
            .Where(x => x.Audited is { Required: true })
            .SelectMany(x => (x.Endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods ?? new List<string>())
                .Select(m => (Key: PlatformRoutes.Normalize(m, x.Endpoint.RoutePattern.RawText ?? string.Empty), x.Audited!.EventType)))
            .ToList();

        var seeded = await SeedProjectAndRunAsync(_tenant);
        var artifact = await WriteArtifactAsync(_tenant, seeded, seeded.ProjectId, "REQUIRED-SWEEP-MARKER");
        var author = await PersonaTenant.ScalarGuidAsync("SELECT RoleId FROM tenancy.Roles WHERE Name = 'Author'");
        var target = _tenant.Users[PersonaTenant.None];
        var exportQueue = Guid.NewGuid();
        await PersonaTenant.ScalarAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, CONCAT(N'export-sweep-', LEFT(CONVERT(NVARCHAR(36), @Q), 8))); SELECT 0;",
            ("@Q", exportQueue), ("@T", _tenant.TenantId), ("@P", seeded.ProjectId));

        // One scenario per Required route: the request that would succeed, and the proof that nothing was applied.
        var scenarios = new Dictionary<string, (Func<HttpClient, Task<HttpResponseMessage>> Send, Func<HttpResponseMessage, Task> NothingApplied)>(StringComparer.Ordinal)
        {
            ["PUT api/v1/llm/provider-keys/{}"] = (
                c => c.PutAsJsonAsync("/api/v1/llm/provider-keys/openai", new { apiKey = "sk-proj-" + new string('q', 48) }),
                async _ => Assert.Equal(0L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM llm.TenantProviderKeys WHERE TenantId = @T", ("@T", _tenant.TenantId)))),
            ["PUT api/v1/projects/{}/llm/provider-keys/{}"] = (
                c => c.PutAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/llm/provider-keys/anthropic", new { apiKey = "sk-ant-" + new string('r', 48) }),
                async _ => Assert.Equal(0L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM llm.ProjectProviderKeys WHERE TenantId = @T", ("@T", _tenant.TenantId)))),
            ["POST api/v1/personas/assign"] = (
                c => c.PostAsJsonAsync("/api/v1/personas/assign", new { userId = target, personaRoleId = author }),
                async _ => Assert.Equal(0L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE UserId = @U AND RoleId = @R", ("@U", target), ("@R", author)))),
            ["PUT api/v1/tenant/approval-settings"] = (
                c => c.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false }),
                async _ => Assert.Equal(0L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantApprovalSettings WHERE TenantId = @T AND RequireSecondPerson = 0", ("@T", _tenant.TenantId)))),
            ["POST api/v1/projects/{}/members"] = (
                c => c.PostAsJsonAsync($"/api/v1/projects/{seeded.ProjectId}/members", new { userId = target, personaRoleId = author }),
                async _ => Assert.Equal(0L, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P AND UserId = @U", ("@P", seeded.ProjectId), ("@U", target)))),
            ["GET api/v1/audit/events/export"] = (
                c => c.GetAsync("/api/v1/audit/events/export?" + _held.AuditFromQuery), // from the time of the hold: the held tenant keeps a long audit trail, and an unfiltered export of all of it outlasts the request
                async r => Assert.DoesNotContain("Sequence", await r.Content.ReadAsStringAsync(), StringComparison.Ordinal)),
            ["GET api/v1/queues/{}/items/export"] = (
                c => c.GetAsync($"/api/v1/queues/{exportQueue}/items/export"),
                r =>
                {
                    Assert.NotEqual("text/csv", r.Content.Headers.ContentType?.MediaType);
                    Assert.False(r.Content.Headers.ContentDisposition is not null, "no attachment may be sent when the audit record cannot be written");
                    return Task.CompletedTask;
                }),
            ["GET api/v1/artifacts/{}/content"] = (
                c => c.GetAsync($"/api/v1/artifacts/{artifact}/content"),
                async r => Assert.DoesNotContain("REQUIRED-SWEEP-MARKER", await r.Content.ReadAsStringAsync(), StringComparison.Ordinal)),
        };

        // Required routes whose fail-closed proof needs a host this factory does not build (here: a login store, which is None in this factory, so the
        // routes answer 501 before any audit write). Each is proven by the named test instead; a route not in either list still fails this test.
        var provenElsewhere = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["POST api/v1/credential-logins"] = "CredentialLoginsHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingIsCreatedOrQueued",
            ["POST api/v1/credential-logins/{}/vault-check"] = "CredentialLoginsHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingIsCreatedOrQueued",
            ["POST api/v1/connection-links"] = "ProjectConnectionLinksHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingChanges",
            ["PUT api/v1/connection-links/{}"] = "ProjectConnectionLinksHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingChanges",
            ["POST api/v1/connection-links/revisions/{}/approve"] = "ProjectConnectionLinksHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingChanges",
            ["POST api/v1/connection-links/revisions/{}/reject"] = "ProjectConnectionLinksHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingChanges",
            ["POST api/v1/connection-links/revisions/{}/withdraw"] = "ProjectConnectionLinksHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingChanges",
            ["POST api/v1/connection-links/revisions/{}/login-checks"] = "LinkLoginCheckHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNoJobIsCreated",
            ["DELETE api/v1/connection-links/{}"] = "ProjectConnectionLinksHttpTests.WhenTheRequiredAuditWriteFails_Is503_AndNothingChanges",
            ["POST api/v1/projects/{}/table-preview"] = "TablePreviewHttpTests.GrantedAuditFailure_Is503_AndNoRowsLeave",
        };

        Assert.True(required.Count >= 6, "Expected the Required endpoints, found " + required.Count);
        var missing = required.Select(r => r.Key).Where(k => !scenarios.ContainsKey(k) && !provenElsewhere.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "Required endpoints without a fail-closed scenario: " + string.Join(", ", missing));
        Assert.Contains(required, r => r.EventType == "llm.project-key.set");

        // Only GRANTED appends of the Required types fail: the pre-effect write fails (503), and the deferred Error row AUDIT_WRITE_FAILED can still be stored.
        required = required.Where(r => !provenElsewhere.ContainsKey(r.Key)).ToList();
        var failingTypes = required.Select(r => r.EventType).Distinct().ToArray();
        using var failing = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.Replace(ServiceDescriptor.Singleton<AgentPlatform.Audit.Application.IAuditStore>(sp =>
            new SelectivelyFailingAuditStore(ActivatorUtilities.CreateInstance<AgentPlatform.Audit.Infrastructure.SqlAuditStore>(sp), failingTypes, grantedOnly: true)))));
        var marker = "required-sweep/" + Guid.NewGuid().ToString("N");
        using var admin = await _tenant.ClientAsync(failing, "Admin");
        admin.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        foreach (var (key, eventType) in required)
        {
            var (send, nothingApplied) = scenarios[key];
            using var response = await send(admin);
            Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{key} answered {(int)response.StatusCode}, expected 503");
            await nothingApplied(response);
        }

        await AuditQueueProbe.WaitIdleAsync(failing.Services);
        var rows = await AuditRows.WaitAsync(marker, r => failingTypes.All(t => r.Any(x => x.EventType == t && x.ReasonCode == "AUDIT_WRITE_FAILED")));
        Assert.All(failingTypes, t =>
        {
            var row = Assert.Single(rows, r => r.EventType == t && r.ReasonCode == "AUDIT_WRITE_FAILED");
            Assert.Equal("Error", row.Outcome);
        });
        Assert.DoesNotContain(rows, r => failingTypes.Contains(r.EventType) && r.Outcome == "Granted");
        await PersonaTenant.ScalarAsync("DELETE FROM queues.WorkQueues WHERE QueueId = @Q; SELECT 0;", ("@Q", exportQueue));
    }

    /// <summary>C50 settings: the Admin sets the retention (204) and reads it back; 0 and 366 are 400; a non-Admin is 403; another tenant's setting is unaffected.</summary>
    [Fact]
    public async Task Settings_AdminSetsRetention_WithBounds()
    {
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        Assert.Equal(30, (await (await admin.GetAsync("/api/v1/artifacts/settings")).Content.ReadFromJsonAsync<ArtifactSettingsHttpDto>())!.RetentionDays);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/v1/artifacts/settings", new ArtifactSettingsHttpDto(7))).StatusCode);
        Assert.Equal(7, (await (await admin.GetAsync("/api/v1/artifacts/settings")).Content.ReadFromJsonAsync<ArtifactSettingsHttpDto>())!.RetentionDays);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/artifacts/settings", new ArtifactSettingsHttpDto(0))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/artifacts/settings", new ArtifactSettingsHttpDto(366))).StatusCode);

        using var author = await _tenant.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.Forbidden, (await author.PutAsJsonAsync("/api/v1/artifacts/settings", new ArtifactSettingsHttpDto(1))).StatusCode);
        Assert.Equal("7", await ScalarAsync("SELECT RetentionDays FROM artifacts.TenantArtifactSettings WHERE TenantId = @T", ("@T", _tenant.TenantId)));
        Assert.Equal(_tenant.Users["Admin"].ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), UpdatedByUserId) FROM artifacts.TenantArtifactSettings WHERE TenantId = @T", ("@T", _tenant.TenantId)), ignoreCase: true);
    }

    /// <summary>C49: the Platform API provider holds only the read side of the artifact store: no writer, no deleter, no metadata writer; only the reader resolves.</summary>
    [Fact]
    public void ArtifactStoreIsReadOnlyInApi()
    {
        var services = _factory.Services;
        Assert.Null(services.GetService<IArtifactStore>());
        Assert.Null(services.GetService<IArtifactWriter>());
        Assert.Null(services.GetService<IArtifactMetadataStore>());
        Assert.Null(services.GetService<ArtifactPurgeService>());
        Assert.NotNull(services.GetService<IArtifactReader>());
        Assert.IsNotAssignableFrom<IArtifactStore>(services.GetRequiredService<IArtifactReader>());
        Assert.NotNull(services.GetService<IArtifactContentReader>());
    }
}
