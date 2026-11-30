// File: BrowserRunnerAdapterTests.cs
// build-browser-engine part 2: the Runner's two REAL adapters for the Browser engine's ports, exercised over fakes of what lies behind them (the Broker client and the artifact reader).
//   BrokerSecureValueLeaser (BE-C22, build-destination-simplification deliverable 4): asks the Broker for the Credential asset's target type and scope, for the run, NAMING THE
//     BROWSER CONNECTION (the Broker binds the lease to its Active revision and start-URL destination), inside the run's tenant scope; hands out a fresh redacted holder per
//     Reveal and clears the dictionary the secret returned; revokes exactly once when disposed, on every path, inside the tenant scope again; a Broker refusal is an exception (the
//     engine reports CREDENTIAL_UNAVAILABLE) and no lease is left behind.
//   RunnerBrowserUploadResolver (BE-C43): resolves only artifacts of the run's own tenant, project and run; anything else (another run, another project, not an id, a path, a
//     screenshot or trace content type, over 16 MiB, more than ten) is ONE answer, null.
//   SqlCredentialAssetResolver (deliverable 4, against the test database): the run's project Credential asset wins over the shared one; another project's asset, another tenant's,
//     a non-Credential asset and a missing name are ONE answer, null; no value column is read.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.BrowserEngine.Application.Execution;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The Runner adapters of the Browser engine.</summary>
public sealed class BrowserRunnerAdapterTests
{
    private sealed class FakeBroker : ICredentialBrokerClient
    {
        public List<CredentialLeaseRequest> Requests { get; } = new();

        public List<Guid?> TenantsAtRequest { get; } = new();

        public List<Guid?> TenantsAtRevoke { get; } = new();

        public int Revokes { get; private set; }

        public bool Refuse { get; set; }

        /// <summary>When set, the refusal is a Broker denial carrying this stable code (as the real client throws it).</summary>
        public string? RefuseCode { get; set; }

        /// <summary>Records the request and the tenant scope in force, and returns a lease with a fixed username and password (or throws when told to refuse).</summary>
        public Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            TenantsAtRequest.Add(ServiceCallScope.TenantId);
            if (RefuseCode is not null)
            {
                throw new AgentPlatform.AgentRuntime.Domain.Exceptions.CredentialCheckoutDeniedException("denied", RefuseCode);
            }

            if (Refuse)
            {
                throw new InvalidOperationException("denied");
            }

            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new CredentialLease(Guid.NewGuid(), request.RunId, request.Scope, now, now.AddMinutes(1), new LeasedSecret(new Dictionary<string, string> { ["username"] = "alice", ["password"] = "S3cr3t-PW" })));
        }

        /// <summary>Counts the revoke and records the tenant scope in force.</summary>
        public Task RevokeAsync(CredentialLease lease, CancellationToken ct)
        {
            Revokes++;
            TenantsAtRevoke.Add(ServiceCallScope.TenantId);
            return Task.CompletedTask;
        }
    }

    /// <summary>BE-C22: the lease is requested for the asset's target type and scope and the browser connection, inside the run's tenant scope; each Reveal is a fresh holder; the lease is revoked exactly once, in the tenant scope.</summary>
    [Fact]
    public async Task BrokerLeaseIsRequestedForTheTenantAndRevokedOnce()
    {
        var broker = new FakeBroker();
        var tenant = Guid.NewGuid();
        var run = Guid.NewGuid();
        var leaser = new BrokerSecureValueLeaser(broker);

        var connection = Guid.NewGuid();
        var lease = await leaser.LeaseAsync(tenant, run, "node-1", connection, new CredentialAssetPointer(Guid.NewGuid(), "Browser", "portal-login"), TimeSpan.FromSeconds(45), default);
        var password = lease.Reveal("password")!;
        var again = lease.Reveal("password")!;
        Assert.Equal("S3cr3t-PW", password.Reveal());
        password.Clear();
        Assert.Equal("S3cr3t-PW", again.Reveal()); // another holder, not cleared by the first
        Assert.Equal("alice", lease.Reveal("username")!.Reveal());
        Assert.Null(lease.Reveal("pin"));
        await lease.DisposeAsync();
        await lease.DisposeAsync();

        var request = Assert.Single(broker.Requests);
        Assert.Equal(("Browser", "portal-login"), (request.Scope.TargetType, request.Scope.ScopeName));
        Assert.Equal(run, request.RunId.Value);
        Assert.Equal(connection, request.ConnectionId); // the Broker binds the lease to this connection's Active revision (D2 refuses a browser lease without one)
        Assert.Equal(TimeSpan.FromSeconds(45), request.RequestedTtl);
        Assert.Equal(tenant, broker.TenantsAtRequest.Single());
        Assert.Equal(1, broker.Revokes);
        Assert.Equal(tenant, broker.TenantsAtRevoke.Single());
        Assert.Null(ServiceCallScope.TenantId); // the scope does not leak out of the call
    }

    /// <summary>BE-C22: a Broker refusal is an exception and no lease is left to revoke.</summary>
    [Fact]
    public async Task BrokerRefusalThrowsAndLeavesNoLease()
    {
        var broker = new FakeBroker { Refuse = true };

        await Assert.ThrowsAsync<InvalidOperationException>(() => new BrokerSecureValueLeaser(broker).LeaseAsync(Guid.NewGuid(), Guid.NewGuid(), "n", Guid.NewGuid(), new CredentialAssetPointer(Guid.NewGuid(), "Browser", "portal-login"), TimeSpan.FromSeconds(30), default));

        Assert.Equal(0, broker.Revokes);
    }

    /// <summary>
    /// build-project-connections R3-B5: a Broker denial LOGIN_NOT_IN_VAULT becomes the typed SecureValueNotInVaultException (the browser runtime reports LOGIN_NOT_IN_VAULT and the step fails with the plain
    /// message); every other denial stays an ordinary failure; no lease is left to revoke either way.
    /// </summary>
    [Fact]
    public async Task BrokerLoginNotInVaultDenial_IsTheTypedException_AndAnyOtherDenialIsNot()
    {
        var pointer = new CredentialAssetPointer(Guid.NewGuid(), "Browser", "portal-login");
        var notInVault = new FakeBroker { RefuseCode = "LOGIN_NOT_IN_VAULT" };
        await Assert.ThrowsAsync<SecureValueNotInVaultException>(() => new BrokerSecureValueLeaser(notInVault).LeaseAsync(Guid.NewGuid(), Guid.NewGuid(), "n", Guid.NewGuid(), pointer, TimeSpan.FromSeconds(30), default));

        var other = new FakeBroker { RefuseCode = "PROJECT_NOT_LINKED" };
        var error = await Assert.ThrowsAsync<AgentPlatform.AgentRuntime.Domain.Exceptions.CredentialCheckoutDeniedException>(() => new BrokerSecureValueLeaser(other).LeaseAsync(Guid.NewGuid(), Guid.NewGuid(), "n", Guid.NewGuid(), pointer, TimeSpan.FromSeconds(30), default));
        Assert.Equal("PROJECT_NOT_LINKED", error.Code);
        Assert.Equal(0, notInVault.Revokes);
    }

    private sealed class FakeReader : IArtifactContentReader
    {
        private readonly Dictionary<Guid, ArtifactMetadata> _items = new();

        /// <summary>Adds an artifact the fake reader can find.</summary>
        public void Add(ArtifactMetadata metadata) => _items[metadata.ArtifactId] = metadata;

        /// <summary>Finds an added artifact only when it belongs to the asking tenant.</summary>
        public Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken) =>
            Task.FromResult(_items.TryGetValue(artifactId, out var m) && m.TenantId == tenantId ? m : null);

        /// <summary>Returns three fixed bytes.</summary>
        public Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken) => Task.FromResult(new byte[] { 1, 2, 3 });
    }

    private sealed class FakeAttribution : IRunAttributionReader
    {
        private readonly Guid _project;

        /// <summary>Creates the attribution reader over the project every run belongs to.</summary>
        public FakeAttribution(Guid project) => _project = project;

        /// <summary>Answers the fixed project for every run.</summary>
        public Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken) => Task.FromResult(new RunAttribution(_project, null));
    }

    /// <summary>Builds the metadata of a committed artifact of a tenant, project and run with a content type and size.</summary>
    private static ArtifactMetadata Meta(Guid tenant, Guid project, Guid run, string type = "application/octet-stream", long size = 3)
    {
        var now = DateTime.UtcNow;
        return new ArtifactMetadata(Guid.NewGuid(), tenant, project, run, Guid.NewGuid(), null, "Committed", size, 0, now, now.AddDays(1), now.AddDays(1), null, type);
    }

    /// <summary>BE-C43: an artifact of the run resolves to a file with a fixed name; every other case is the same null answer.</summary>
    [Fact]
    public async Task UploadsResolveOnlyArtifactsOfTheRun()
    {
        var (tenant, project, run) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var reader = new FakeReader();
        var mine = Meta(tenant, project, run);
        var otherRun = Meta(tenant, project, Guid.NewGuid());
        var otherProject = Meta(tenant, Guid.NewGuid(), run);
        var screenshot = Meta(tenant, project, run, "image/png");
        var trace = Meta(tenant, project, run, "application/zip");
        var huge = Meta(tenant, project, run, size: 17L * 1024 * 1024);
        foreach (var m in new[] { mine, otherRun, otherProject, screenshot, trace, huge })
        {
            reader.Add(m);
        }

        var resolver = new RunnerBrowserUploadResolver(reader, new FakeAttribution(project));

        var files = await resolver.ResolveAsync(tenant, run, new[] { mine.ArtifactId.ToString("D") }, default);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(files!).Content);
        Assert.StartsWith("upload-", files![0].Name, StringComparison.Ordinal);
        Assert.EndsWith(".bin", files[0].Name, StringComparison.Ordinal);

        foreach (var reference in new[] { otherRun.ArtifactId.ToString("D"), otherProject.ArtifactId.ToString("D"), screenshot.ArtifactId.ToString("D"), trace.ArtifactId.ToString("D"), huge.ArtifactId.ToString("D"), Guid.NewGuid().ToString("D"), "C:\\Windows\\win.ini", "..\\..\\x", "\\\\server\\share", mine.ArtifactId.ToString("N") })
        {
            Assert.Null(await resolver.ResolveAsync(tenant, run, new[] { reference }, default));
        }

        Assert.Null(await resolver.ResolveAsync(Guid.NewGuid(), run, new[] { mine.ArtifactId.ToString("D") }, default)); // another tenant
        Assert.Null(await resolver.ResolveAsync(tenant, run, Enumerable.Repeat(mine.ArtifactId.ToString("D"), 11).ToArray(), default));
        Assert.Null(await resolver.ResolveAsync(tenant, run, new[] { mine.ArtifactId.ToString("D"), otherRun.ArtifactId.ToString("D") }, default)); // one bad reference refuses all
    }

    /// <summary>Runs one statement against the test database.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Deliverable 4: the real resolver over assets.Assets: project row wins, shared rows reach every project, and every other case is the same null.</summary>
    [Fact]
    public async Task CredentialAssetResolverAppliesTenantAndProjectScope()
    {
        // Queue step 16: the fixed Test Main tenant and its Maker, Acme Corp as the other tenant; asset names carry a tag unique to this run, and every row is removed again.
        await FixedTestData.EnsureAsync();
        await using var rows = new AgentPlatform.AgentRunner.Tests.TestSupport.SqlTestSupport.RowSet();
        var (tenant, otherTenant, user, projectA, projectB) = (FixedTestData.TestMain, FixedTestData.AcmeCorp, FixedTestData.Users.MainMaker, Guid.NewGuid(), Guid.NewGuid());
        var tag = Guid.NewGuid().ToString("N")[..8];
        string portalLogin = "Portal login " + tag, bLogin = "B login " + tag, foreignLogin = "Foreign login " + tag, plainText = "Plain text " + tag, missingLogin = "Missing login " + tag;
        rows.AddAssets(tenant, portalLogin, bLogin, plainText);
        rows.AddAssets(otherTenant, foreignLogin);
        foreach (var p in new[] { projectA, projectB })
        {
            rows.AddProject(p);
            await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", p), ("@T", tenant), ("@N", "proj-" + p.ToString("N")), ("@U", user));
        }

        const string insert = "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, @P, @N, 5, N'Browser', @S);";
        var (shared, overridden, onlyB, foreign) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecAsync(insert, ("@A", shared), ("@T", tenant), ("@P", null), ("@N", portalLogin), ("@S", "portal-login"));
        await ExecAsync(insert, ("@A", overridden), ("@T", tenant), ("@P", projectA), ("@N", portalLogin), ("@S", "portal-login-a"));
        await ExecAsync(insert, ("@A", onlyB), ("@T", tenant), ("@P", projectB), ("@N", bLogin), ("@S", "portal-login-b"));
        await ExecAsync(insert, ("@A", foreign), ("@T", otherTenant), ("@P", null), ("@N", foreignLogin), ("@S", "portal-login"));
        await ExecAsync("INSERT INTO assets.Assets (TenantId, ProjectId, Name, AssetTypeId, TextValue) VALUES (@T, NULL, @N, 1, N'not a credential');", ("@T", tenant), ("@N", plainText));

        var resolver = new SqlCredentialAssetResolver(TestDatabase.ConnectionString());

        Assert.Equal(new CredentialAssetPointer(overridden, "Browser", "portal-login-a"), await resolver.ResolveAsync(tenant, projectA, portalLogin, default)); // project wins
        Assert.Equal(new CredentialAssetPointer(shared, "Browser", "portal-login"), await resolver.ResolveAsync(tenant, projectB, portalLogin, default));      // shared reaches B
        Assert.Equal(new CredentialAssetPointer(shared, "Browser", "portal-login"), await resolver.ResolveAsync(tenant, Guid.Empty, portalLogin, default));    // a project-less run: shared only
        Assert.Null(await resolver.ResolveAsync(tenant, projectA, bLogin, default));          // another project's asset
        Assert.Null(await resolver.ResolveAsync(tenant, Guid.Empty, bLogin, default));
        Assert.Null(await resolver.ResolveAsync(tenant, projectA, foreignLogin, default));    // another tenant's asset
        Assert.Null(await resolver.ResolveAsync(tenant, projectA, plainText, default));       // not a Credential asset
        Assert.Null(await resolver.ResolveAsync(tenant, projectA, missingLogin, default));
        Assert.Null(await resolver.ResolveAsync(tenant, projectA, new string('x', 201), default));
    }
}
