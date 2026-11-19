// File: BrowserRunnerAdapterTests.cs
// build-browser-engine part 2: the Runner's two REAL adapters for the Browser engine's ports, exercised over fakes of what lies behind them (the Broker client and the artifact reader).
//   BrokerSecureValueLeaser (BE-C22): asks the Broker for target type Browser and the tool's scope, for the run, inside the run's tenant scope; hands out a fresh redacted holder per
//     Reveal and clears the dictionary the secret returned; revokes exactly once when disposed, on every path, inside the tenant scope again; a Broker refusal is an exception (the
//     engine reports CREDENTIAL_UNAVAILABLE) and no lease is left behind.
//   RunnerBrowserUploadResolver (BE-C43): resolves only artifacts of the run's own tenant, project and run; anything else (another run, another project, not an id, a path, a
//     screenshot or trace content type, over 16 MiB, more than ten) is ONE answer, null.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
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

        /// <summary>Records the request and the tenant scope in force, and returns a lease with a fixed username and password (or throws when told to refuse).</summary>
        public Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            TenantsAtRequest.Add(ServiceCallScope.TenantId);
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

    /// <summary>BE-C22: the lease is requested for target Browser and the tool's scope inside the run's tenant scope; each Reveal is a fresh holder; the lease is revoked exactly once, in the tenant scope.</summary>
    [Fact]
    public async Task BrokerLeaseIsRequestedForTheTenantAndRevokedOnce()
    {
        var broker = new FakeBroker();
        var tenant = Guid.NewGuid();
        var run = Guid.NewGuid();
        var leaser = new BrokerSecureValueLeaser(broker);

        var lease = await leaser.LeaseAsync(tenant, run, "node-1", "portal-login", TimeSpan.FromSeconds(45), default);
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

        await Assert.ThrowsAsync<InvalidOperationException>(() => new BrokerSecureValueLeaser(broker).LeaseAsync(Guid.NewGuid(), Guid.NewGuid(), "n", "portal-login", TimeSpan.FromSeconds(30), default));

        Assert.Equal(0, broker.Revokes);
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
}
