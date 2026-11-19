// File: SecretsAuditTests.cs
// The secrets seam's optional audit sink end to end: a real PlatformSecretProvider over an in-memory store reports its FIRST read, a VERSION CHANGE and the
// outcome of a key-set refresh (accepted, and refused with the fixed reason code) to the audit adapter, which writes rows through the real writer. Proven:
// the events carry the logical secret NAME and nothing else (no key material, no vault path, no version label); a cached read writes nothing; a provider with no
// sink behaves exactly as before; and the buffered sink holds early events until the database is reachable (start-up ordering).

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.Audit.SecretsAdapter;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.Audit.Tests;

/// <summary>Secret audit events by name only.</summary>
public sealed class SecretsAuditTests
{
    private sealed class MemoryStore : ISecretStore
    {
        private readonly Dictionary<string, List<string>> _versions = new();
        private readonly FakeTime _time;

        public MemoryStore(FakeTime time) => _time = time;

        public void Put(string name, string value)
        {
            if (!_versions.TryGetValue(name, out var list))
            {
                _versions[name] = list = new List<string>();
            }

            list.Add(value);
        }

        public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct) =>
            Task.FromResult(new SecretValue(_versions[name.Value][^1], _versions[name.Value].Count.ToString(), _time.GetUtcNow()));

        public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct) =>
            Task.FromResult(new SecretValue(_versions[name.Value][int.Parse(version) - 1], version, _time.GetUtcNow()));

        public Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SecretVersionInfo>>(Array.Empty<SecretVersionInfo>());
    }

    private sealed class CaptureSink : ISecretAuditSink
    {
        public List<SecretAuditEvent> Events { get; } = new();

        public void Record(SecretAuditEvent auditEvent) => Events.Add(auditEvent);
    }

    private static string Key() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    private static string Ring(string active, int generation, params (string Id, string Key)[] keys) =>
        SecretKeyRing.ToJson(keys.ToDictionary(k => k.Id, k => (string?)k.Key), active, generation, null, null);

    private static PlatformSecretProvider Provider(MemoryStore store, FakeTime time, ISecretAuditSink? sink) =>
        new(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance, sink);

    /// <summary>First read, version change, accepted and refused refresh are reported by name; a cached read is not; nothing else is in the events.</summary>
    [Fact]
    public async Task ProviderReports_FirstRead_VersionChange_AndRefreshOutcomes_ByNameOnly()
    {
        var time = new FakeTime();
        var store = new MemoryStore(time);
        var sink = new CaptureSink();
        var provider = Provider(store, time, sink);
        var (a, b, c) = (Key(), Key(), Key());
        var name = new SecretName("ring/x");
        store.Put("ring/x", Ring("id-a", 2, ("id-a", a), ("id-b", b)));

        await provider.GetKeyRingAsync(name);
        await provider.GetKeyRingAsync(name);
        await provider.GetKeyRingAsync(name);
        Assert.Equal(new[] { SecretAuditKind.FirstRead, SecretAuditKind.RefreshAccepted }, sink.Events.Select(e => e.Kind).ToArray());

        // A refresh that drops a key still needed is REFUSED: the version changed, the set did not.
        store.Put("ring/x", Ring("id-a", 3, ("id-a", a), ("id-c", c)));
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.RefreshAsync();
        Assert.Equal(new[] { SecretAuditKind.VersionChanged, SecretAuditKind.RefreshRefused }, sink.Events.Skip(2).Select(e => e.Kind).ToArray());
        Assert.Equal("DroppedKeyInUse", sink.Events[^1].ReasonCode);

        // An announced change (same keys, higher generation) is accepted.
        store.Put("ring/x", Ring("id-a", 4, ("id-a", a), ("id-b", b)));
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.RefreshAsync();
        Assert.Contains(sink.Events.Skip(4), e => e.Kind == SecretAuditKind.RefreshAccepted);

        Assert.All(sink.Events, e => Assert.Equal("ring/x", e.SecretName));
        var text = string.Join("|", sink.Events.Select(e => e.ToString()));
        foreach (var secret in new[] { a, b, c, "id-a", "id-b", "id-c" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    /// <summary>With no sink the provider behaves exactly as before (the Secrets suite relies on this).</summary>
    [Fact]
    public async Task NoSink_ChangesNothing()
    {
        var time = new FakeTime();
        var store = new MemoryStore(time);
        store.Put("plain", "value-1");
        var provider = Provider(store, time, null);
        Assert.Equal("value-1", (await provider.GetAsync(new SecretName("plain"))).Reveal());
    }

    /// <summary>A sink that throws never reaches the caller of the provider.</summary>
    [Fact]
    public async Task AThrowingSink_NeverBreaksARead()
    {
        var time = new FakeTime();
        var store = new MemoryStore(time);
        store.Put("plain", "value-1");
        var provider = Provider(store, time, new ThrowingSink());
        Assert.Equal("value-1", (await provider.GetAsync(new SecretName("plain"))).Reveal());
    }

    private sealed class ThrowingSink : ISecretAuditSink
    {
        public void Record(SecretAuditEvent auditEvent) => throw new InvalidOperationException("sink down");
    }

    /// <summary>
    /// End to end through the adapter and the buffered sink: events produced while the database is unreachable are written once it is up, as the system
    /// principal, with only the secret name in the row, and no key material or vault path anywhere.
    /// </summary>
    [Fact]
    public async Task Adapter_WritesRows_AfterTheDatabaseComesUp_WithNoSecretMaterial()
    {
        var connections = new SwitchableConnections();
        using var h = AuditHarness.Create(o => o.BufferRetryDelayMs = 50, connections);
        h.Catalog.Register(new SecretsAuditEventTypes());
        var background = new AuditBackgroundSink(h.Writer, h.Context, h.Options, NullLogger<AuditBackgroundSink>.Instance);
        await background.StartAsync(CancellationToken.None);
        var adapter = new SecretAuditSinkAdapter(background, h.Builder);

        var time = new FakeTime();
        var store = new MemoryStore(time);
        var provider = Provider(store, time, adapter);
        var (a, b, c) = (Key(), Key(), Key());
        store.Put("service-auth/runner-public-key", Ring("id-a", 2, ("id-a", a), ("id-b", b)));
        await provider.GetKeyRingAsync(new SecretName("service-auth/runner-public-key"));
        store.Put("service-auth/runner-public-key", Ring("id-a", 3, ("id-a", a), ("id-c", c)));
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.RefreshAsync();

        await Task.Delay(300);
        Assert.True(connections.Refused > 0);      // the database is not up: the pump keeps retrying, nothing is lost
        connections.Up = true;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        List<AuditRecord> rows;
        do
        {
            await Task.Delay(100);
            rows = await h.RowsAsync();
        }
        while (rows.Count < 4 && DateTime.UtcNow < deadline);

        await background.StopAsync(CancellationToken.None);
        Assert.Equal(
            new[] { SecretsAuditEventTypes.FirstRead, SecretsAuditEventTypes.RefreshAccepted, SecretsAuditEventTypes.VersionChanged, SecretsAuditEventTypes.RefreshRefused },
            rows.Select(r => r.EventType).ToArray());
        Assert.All(rows, r =>
        {
            Assert.Equal("secrets", r.Category);
            Assert.Equal("Service", r.PrincipalType);
            Assert.Equal("system:audit-tests", r.ClientId);
            Assert.Equal("{\"secretName\":\"service-auth/runner-public-key\"}", r.AttributesJson);
        });
        var refused = rows[^1];
        Assert.Equal(("Denied", "DroppedKeyInUse"), (refused.Outcome, refused.ReasonCode));
        var allText = string.Join("|", rows.Select(r => $"{r.AttributesJson}|{r.ReasonCode}|{r.ScopeName}|{r.TargetSystem}|{r.CalledEndpoint}"));
        foreach (var secret in new[] { a, b, c, "id-a", "id-c", "secret/data", "agentplatform/" })
        {
            Assert.DoesNotContain(secret, allText, StringComparison.Ordinal);
        }
    }

    private static async Task<List<AuditRecord>> RowsSafeAsync(AuditHarness h) => (await h.RowsAsync());

    /// <summary>The page-size ceiling of the reader: a request for 1000 rows returns at most 200 and a cursor.</summary>
    [Fact]
    public async Task Reader_ClampsThePageSizeTo200()
    {
        using var h = AuditHarness.Create();
        await Task.WhenAll(Enumerable.Range(0, 205).Select(i => Task.Run(() => h.AppendAsync("r" + i))));
        var first = await h.Store.QueryAsync(new AuditQuery { PageSize = 1000 }, CancellationToken.None);
        Assert.Equal(200, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.True(first.Items[0].Sequence > first.Items[^1].Sequence);   // newest first
        var second = await h.Store.QueryAsync(new AuditQuery { PageSize = 1000, BeforeSequence = first.NextCursor }, CancellationToken.None);
        Assert.Equal(5, second.Items.Count);
        Assert.Null(second.NextCursor);
        Assert.Equal(1, (await h.Store.QueryAsync(new AuditQuery { PageSize = 0 }, CancellationToken.None)).Items.Count);
    }
}
