// File: ArtifactStoreTests.cs
// Tests of the artifact store (build-connector-framework D8; controls C37, C38, C39, C41, C50). Everything that is a claim about data runs
// against the real SQL Server database named by AGENTPLATFORM_TEST_DATABASE, with the real Local backend and the real encryption: the
// artifact write order, the committed-only read rule, tenant isolation, envelope encryption (no plaintext on disk, swapped and tampered
// files refused, KEK rotation and re-wrap, a missing key is an error), quotas and the retention purge. The key ring is random per run.

using System.Text;
using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Services;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.Artifacts.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.Artifacts.Tests.ArtifactTestSupport;

namespace AgentPlatform.Artifacts.Tests;

/// <summary>A clock a fixed span ahead of the real one.</summary>
internal sealed class OffsetTimeProvider : TimeProvider
{
    private readonly TimeSpan _offset;

    /// <summary>Creates the clock.</summary>
    /// <param name="offset">How far ahead of real time it runs.</param>
    public OffsetTimeProvider(TimeSpan offset) => _offset = offset;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _offset;
}

/// <summary>A backend whose put stores the object and then throws, standing in for a crash between the put and the commit.</summary>
internal sealed class CrashAfterPutStore : IArtifactStore
{
    private readonly IArtifactStore _inner;

    /// <summary>Wraps a real backend.</summary>
    /// <param name="inner">The backend.</param>
    public CrashAfterPutStore(IArtifactStore inner) => _inner = inner;

    /// <inheritdoc/>
    public async Task<long> PutAsync(ArtifactKey key, byte[] ciphertext, CancellationToken cancellationToken)
    {
        await _inner.PutAsync(key, ciphertext, cancellationToken);
        throw new IOException("simulated crash after the put");
    }

    /// <inheritdoc/>
    public Task<byte[]?> GetAsync(ArtifactKey key, CancellationToken cancellationToken) => _inner.GetAsync(key, cancellationToken);

    /// <inheritdoc/>
    public Task DeleteAsync(ArtifactKey key, CancellationToken cancellationToken) => _inner.DeleteAsync(key, cancellationToken);
}

/// <summary>Key, containment, write order, encryption, quota and retention tests.</summary>
public sealed class ArtifactStoreTests
{
    /// <summary>C37: an ArtifactKey has no string constructor and no string factory, empty ids are refused, and the shape is all Guid segments.</summary>
    [Fact]
    public void ArtifactKey_HasNoStringConstructor_AndOnlyGuidSegments()
    {
        var type = typeof(ArtifactKey);
        Assert.Empty(type.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        Assert.DoesNotContain(type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static), m => m.GetParameters().Any(p => p.ParameterType == typeof(string)));

        var t = Guid.NewGuid();
        var r = Guid.NewGuid();
        var n = Guid.NewGuid();
        var a = Guid.NewGuid();
        Assert.Equal($"tenant/{t:D}/project/none/run/{r:D}/step/{n:D}/{a:D}.bin", ArtifactKey.From(t, null, r, n, a).RelativePath);
        Assert.Throws<ArgumentException>(() => ArtifactKey.From(Guid.Empty, null, r, n, a));
        Assert.Throws<ArgumentException>(() => ArtifactKey.From(t, Guid.Empty, r, n, a));
    }

    /// <summary>C37: node ids that look like traversal map to Guid segments, never to path text.</summary>
    [Theory]
    [InlineData("../../x")]
    [InlineData("a/b")]
    [InlineData(@"C:\x")]
    [InlineData(@"..\..")]
    public void NodeIdsLikeTraversal_BecomeGuidSegments(string nodeId)
    {
        var nodeKey = AgentPlatform.LlmGateway.Domain.NodeKey.FromNodeId(nodeId);
        var key = ArtifactKey.From(Guid.NewGuid(), null, Guid.NewGuid(), nodeKey, Guid.NewGuid());
        Assert.DoesNotContain("..", key.RelativePath, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", key.RelativePath, StringComparison.Ordinal);
        Assert.DoesNotContain(":", key.RelativePath, StringComparison.Ordinal);
        Assert.All(key.RelativePath.Split('/'), segment => Assert.Matches("^(tenant|project|run|step|none|[0-9a-f-]{36}(\\.bin)?)$", segment));
    }

    /// <summary>C37: the Local backend refuses any path that resolves outside its root.</summary>
    [Theory]
    [InlineData("../outside.bin")]
    [InlineData("a/../../outside.bin")]
    [InlineData("..")]
    public void LocalStore_RootContainment_RefusesEscapes(string relative)
    {
        var root = Path.Combine(Path.GetTempPath(), "contain-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(() => LocalArtifactStore.ResolveContained(root, relative));
        Assert.StartsWith(Path.GetFullPath(root), LocalArtifactStore.ResolveContained(root, "tenant/x/y.bin"));
    }

    /// <summary>C38, C39: write then read: the document comes back, the row is Committed with the plaintext size, and the file holds no plaintext.</summary>
    [Fact]
    public async Task Write_Read_RoundTrips_AndTheFileHoldsNoPlaintext()
    {
        using var stack = new ArtifactStack();
        var scope = await NewScopeAsync();
        var request = Request(scope, marker: "PLAINTEXT-MARKER-7f3a");

        var result = await stack.Writer().WriteAsync(request, default);

        Assert.NotNull(result.ArtifactId);
        var row = await stack.Reader().FindReadableAsync(scope.TenantId, result.ArtifactId!.Value, default);
        Assert.NotNull(row);
        Assert.Equal(ArtifactStates.Committed, row!.State);
        Assert.Equal(request.Plaintext.Length, row.SizeBytes);
        Assert.Equal(request.Plaintext, await stack.Reader().ReadPlaintextAsync(row, default));
        var file = Directory.EnumerateFiles(stack.Root, "*.bin", SearchOption.AllDirectories).Single();
        var bytes = await File.ReadAllBytesAsync(file);
        Assert.DoesNotContain("PLAINTEXT-MARKER", Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
        Assert.Contains(result.ArtifactId.Value.ToString("D"), file, StringComparison.Ordinal);
    }

    /// <summary>C2, C42: another tenant's lookup of the same artifact id finds nothing.</summary>
    [Fact]
    public async Task OtherTenant_CannotFindTheArtifact()
    {
        using var stack = new ArtifactStack();
        var mine = await NewScopeAsync();
        var theirs = await NewScopeAsync();
        var written = await stack.Writer().WriteAsync(Request(mine), default);

        Assert.NotNull(await stack.Reader().FindReadableAsync(mine.TenantId, written.ArtifactId!.Value, default));
        Assert.Null(await stack.Reader().FindReadableAsync(theirs.TenantId, written.ArtifactId.Value, default));
        Assert.Null(await stack.Reader().FindReadableAsync(theirs.TenantId, Guid.NewGuid(), default));
    }

    /// <summary>C38: two artifacts of different tenants have their files swapped: both reads fail with ARTIFACT_INTEGRITY and return nothing; one tampered byte fails too.</summary>
    [Fact]
    public async Task SwappedAndTamperedFiles_FailWithIntegrity()
    {
        using var stack = new ArtifactStack();
        var a = await NewScopeAsync();
        var b = await NewScopeAsync();
        var ra = (await stack.Writer().WriteAsync(Request(a, "A"), default)).ArtifactId!.Value;
        var rb = (await stack.Writer().WriteAsync(Request(b, "B"), default)).ArtifactId!.Value;
        var rowA = (await stack.Reader().FindReadableAsync(a.TenantId, ra, default))!;
        var rowB = (await stack.Reader().FindReadableAsync(b.TenantId, rb, default))!;
        var fileA = Path.Combine(stack.Root, rowA.Key.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var fileB = Path.Combine(stack.Root, rowB.Key.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var bytesA = await File.ReadAllBytesAsync(fileA);
        var bytesB = await File.ReadAllBytesAsync(fileB);

        await File.WriteAllBytesAsync(fileA, bytesB);
        await File.WriteAllBytesAsync(fileB, bytesA);
        Assert.Equal(ArtifactErrorCodes.Integrity, (await Assert.ThrowsAsync<ArtifactException>(() => stack.Reader().ReadPlaintextAsync(rowA, default))).Code);
        Assert.Equal(ArtifactErrorCodes.Integrity, (await Assert.ThrowsAsync<ArtifactException>(() => stack.Reader().ReadPlaintextAsync(rowB, default))).Code);

        await File.WriteAllBytesAsync(fileA, bytesA);
        bytesA[3] ^= 0x01;
        await File.WriteAllBytesAsync(fileA, bytesA);
        Assert.Equal(ArtifactErrorCodes.Integrity, (await Assert.ThrowsAsync<ArtifactException>(() => stack.Reader().ReadPlaintextAsync(rowA, default))).Code);
    }

    /// <summary>C38: the AAD binds tenant, project, run and artifact: the same bytes and parameters under another artifact id fail even when the hash matches.</summary>
    [Fact]
    public void Aad_BindsTheCiphertextToItsArtifact()
    {
        var (ring, _) = NewRing("k1");
        var t = Guid.NewGuid();
        var r = Guid.NewGuid();
        var a = Guid.NewGuid();
        var sealedArtifact = EnvelopeCrypto.Encrypt(ring, EnvelopeCrypto.Aad(t, null, r, a), Encoding.UTF8.GetBytes("{}"));

        Assert.Equal("{}", Encoding.UTF8.GetString(EnvelopeCrypto.Decrypt(ring, EnvelopeCrypto.Aad(t, null, r, a), sealedArtifact.Crypto, sealedArtifact.Ciphertext)));
        Assert.Equal(ArtifactErrorCodes.Integrity, Assert.Throws<ArtifactException>(() => EnvelopeCrypto.Decrypt(ring, EnvelopeCrypto.Aad(t, null, r, Guid.NewGuid()), sealedArtifact.Crypto, sealedArtifact.Ciphertext)).Code);
        Assert.Equal(ArtifactErrorCodes.Integrity, Assert.Throws<ArtifactException>(() => EnvelopeCrypto.Decrypt(ring, EnvelopeCrypto.Aad(Guid.NewGuid(), null, r, a), sealedArtifact.Crypto, sealedArtifact.Ciphertext)).Code);
        Assert.Equal(ArtifactErrorCodes.Integrity, Assert.Throws<ArtifactException>(() => EnvelopeCrypto.Decrypt(ring, EnvelopeCrypto.Aad(t, Guid.NewGuid(), r, a), sealedArtifact.Crypto, sealedArtifact.Ciphertext)).Code);
    }

    /// <summary>C38: write with K1, activate K2 (K1 stays decrypt-only), read old and new, re-wrap moves the rows to K2, drop K1, every read still works; a row whose KEK is not held is an error.</summary>
    [Fact]
    public async Task KekRotation_RewrapMovesRows_AndMissingKekIsAnError()
    {
        var k1 = "k1-" + Guid.NewGuid().ToString("N")[..8];
        var k2 = "k2-" + Guid.NewGuid().ToString("N")[..8];
        var (ring1, keys1) = NewRing(k1);
        var scope = await NewScopeAsync();
        using var first = new ArtifactStack(ring1);
        var oldId = (await first.Writer().WriteAsync(Request(scope, "old"), default)).ArtifactId!.Value;

        var both = new Dictionary<string, string?>(keys1) { [k2] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) };
        var ring2 = KeyRing.Create(both, k2);
        using var second = new ArtifactStack(ring2, first.Store);
        var newId = (await second.Writer().WriteAsync(Request(scope, "new"), default)).ArtifactId!.Value;
        Assert.Equal(k1, (await second.Metadata.FindAsync(scope.TenantId, oldId, default))!.Crypto!.KekId);
        Assert.Equal(k2, (await second.Metadata.FindAsync(scope.TenantId, newId, default))!.Crypto!.KekId);
        Assert.NotNull(await ReadAsync(second, scope.TenantId, oldId));
        Assert.NotNull(await ReadAsync(second, scope.TenantId, newId));

        var rewrap = new ArtifactKeyRewrapService(second.Metadata, ring2, NullLogger<ArtifactKeyRewrapService>.Instance);
        var (changed, failed) = await rewrap.RewrapAsync(1000, scope.TenantId, default);
        Assert.Equal((1, 0), (changed, failed));
        var counts = await second.Metadata.CountByKekAsync(default);
        Assert.Equal(k2, (await second.Metadata.FindAsync(scope.TenantId, oldId, default))!.Crypto!.KekId);
        Assert.False(counts.ContainsKey(k1), "no row names the old KEK any more");

        var onlyK2 = KeyRing.Create(new Dictionary<string, string?> { [k2] = both[k2] }, k2);
        using var third = new ArtifactStack(onlyK2, first.Store);
        Assert.NotNull(await ReadAsync(third, scope.TenantId, oldId));
        Assert.NotNull(await ReadAsync(third, scope.TenantId, newId));

        var (ringOther, _) = NewRing("other-" + Guid.NewGuid().ToString("N")[..8]);
        using var stranger = new ArtifactStack(ringOther, first.Store);
        Assert.Equal(ArtifactErrorCodes.KeyMissing, (await Assert.ThrowsAsync<ArtifactException>(() => ReadAsync(stranger, scope.TenantId, oldId))).Code);
    }

    private static async Task<byte[]> ReadAsync(ArtifactStack stack, Guid tenantId, Guid artifactId)
    {
        var row = await stack.Reader().FindReadableAsync(tenantId, artifactId, default);
        return await stack.Reader().ReadPlaintextAsync(row!, default);
    }

    /// <summary>C38: a 16-byte key, an all-zero key, a missing active key, an unknown backend and Local in Production each stop the host's registration.</summary>
    [Fact]
    public void Startup_RefusesInvalidKeysAndBackends()
    {
        string Key(int bytes, byte fill = 7) => Convert.ToBase64String(Enumerable.Repeat(fill, bytes).ToArray());
        var good = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

        Assert.Throws<InvalidOperationException>(() => KeyRing.Create(new Dictionary<string, string?> { ["k"] = Key(16) }, "k"));
        Assert.Throws<InvalidOperationException>(() => KeyRing.Create(new Dictionary<string, string?> { ["k"] = Key(32, 0) }, "k"));
        Assert.Throws<InvalidOperationException>(() => KeyRing.Create(new Dictionary<string, string?> { ["k"] = good }, "missing"));
        Assert.Throws<InvalidOperationException>(() => KeyRing.Create(new Dictionary<string, string?> { ["k"] = good }, null));

        InvalidOperationException Register(string backend, string environment, string? key, bool allowLocalInProduction = false)
        {
            var values = new Dictionary<string, string?>
            {
                ["Artifacts:Backend"] = backend,
                ["Artifacts:Local:Root"] = Path.Combine(Path.GetTempPath(), "startup-" + Guid.NewGuid().ToString("N")),
                ["Artifacts:Local:AllowInProduction"] = allowLocalInProduction ? "true" : "false",
                ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = "k",
            };
            if (key is not null)
            {
                values["Artifacts:Encryption:KeyEncryptionKeys:k"] = key;
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            return Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddArtifactsForRunner(configuration, ConnectionString, environment));
        }

        Register("Local", "Development", Key(16));
        Register("Local", "Development", Key(32, 0));
        Register("Local", "Development", null);
        Register("Elsewhere", "Development", good);
        Register("Local", "Production", good);
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddArtifactsReadOnly(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Artifacts:Backend"] = "Local", ["Artifacts:Local:Root"] = Path.GetTempPath() }).Build(), ConnectionString, "Development"));
    }

    /// <summary>C41: a document over the per-artifact limit, a second artifact over the per-run count and bytes over the tenant quota are each refused with their code and write no row.</summary>
    [Fact]
    public async Task Quotas_RefuseWithCodes_AndWriteNothing()
    {
        using var stack = new ArtifactStack();
        var scope = await NewScopeAsync();

        stack.Limits.MaxPlaintextBytes = 50;
        var tooLarge = await stack.Writer().WriteAsync(Request(scope, new string('x', 100)), default);
        Assert.Equal(ArtifactErrorCodes.TooLarge, tooLarge.UnavailableCode);
        Assert.Null(tooLarge.ArtifactId);

        stack.Limits.MaxPlaintextBytes = 16 * 1024 * 1024;
        stack.Limits.MaxArtifactsPerRun = 1;
        Assert.NotNull((await stack.Writer().WriteAsync(Request(scope), default)).ArtifactId);
        Assert.Equal(ArtifactErrorCodes.RunQuota, (await stack.Writer().WriteAsync(Request(scope), default)).UnavailableCode);
        Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", scope.RunId)));

        stack.Limits.MaxArtifactsPerRun = 500;
        stack.Limits.MaxBytesPerRun = 1000;
        Assert.Equal(ArtifactErrorCodes.RunQuota, (await stack.Writer().WriteAsync(Request(scope, new string('y', 990)), default)).UnavailableCode);

        stack.Limits.MaxBytesPerRun = 512L * 1024 * 1024;
        var other = await NewScopeAsync();
        Assert.NotNull((await stack.Writer().WriteAsync(Request(other), default)).ArtifactId);
        stack.Limits.MaxBytesPerTenant = 100;
        Assert.Equal(ArtifactErrorCodes.TenantQuota, (await stack.Writer().WriteAsync(Request(other), default)).UnavailableCode);
        Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE TenantId = @T", ("@T", other.TenantId)));
    }

    /// <summary>C39: a crash between the put and the commit leaves a Pending row that no reader accepts; the purge removes the object and marks it Deleted.</summary>
    [Fact]
    public async Task CrashBetweenPutAndCommit_RowStaysPending_PurgeCleansUp()
    {
        using var stack = new ArtifactStack();
        var scope = await NewScopeAsync();

        var result = await stack.Writer(new CrashAfterPutStore(stack.Store)).WriteAsync(Request(scope), default);

        Assert.Equal(ArtifactErrorCodes.WriteFailed, result.UnavailableCode);
        var artifactId = Guid.Parse((await ScalarAsync("SELECT CONVERT(NVARCHAR(40), ArtifactId) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", scope.RunId)))!);
        Assert.Equal("Pending", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Null(await stack.Reader().FindReadableAsync(scope.TenantId, artifactId, default));
        Assert.Single(Directory.EnumerateFiles(stack.Root, "*.bin", SearchOption.AllDirectories));

        stack.Time = new OffsetTimeProvider(TimeSpan.FromHours(2));
        await stack.Purge().PurgeOnceAsync(100000, default);

        Assert.Equal("Deleted", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Empty(Directory.EnumerateFiles(stack.Root, "*.bin", SearchOption.AllDirectories));
    }

    /// <summary>C50: an artifact past its expiry is purged (object gone, row Deleted, reads find nothing); a fresh one is left alone.</summary>
    [Fact]
    public async Task ExpiredArtifact_IsPurged_FreshOneIsNot()
    {
        using var stack = new ArtifactStack();
        var scope = await NewScopeAsync();
        var fresh = (await stack.Writer().WriteAsync(Request(scope, "fresh"), default)).ArtifactId!.Value;
        var old = (await stack.Writer().WriteAsync(Request(scope, "old"), default)).ArtifactId!.Value;

        stack.Time = new OffsetTimeProvider(TimeSpan.FromDays(31));
        Assert.Null(await stack.Reader().FindReadableAsync(scope.TenantId, old, default));
        await stack.Purge().PurgeOnceAsync(100000, default);

        Assert.Equal("Deleted", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", old)));
        Assert.Empty(Directory.EnumerateFiles(stack.Root, "*.bin", SearchOption.AllDirectories));
        Assert.Null(await stack.Reader().FindReadableAsync(scope.TenantId, fresh, default));

        stack.Time = TimeProvider.System;
        var live = (await stack.Writer().WriteAsync(Request(scope, "live"), default)).ArtifactId!.Value;
        await stack.Purge().PurgeOnceAsync(100000, default);
        Assert.NotNull(await stack.Reader().FindReadableAsync(scope.TenantId, live, default));
    }

    /// <summary>C50: lowering the tenant's retention applies to artifacts that already exist: readers refuse them at once and the purge deletes them.</summary>
    [Fact]
    public async Task LoweringRetention_AppliesToExistingArtifacts()
    {
        using var stack = new ArtifactStack();
        var scope = await NewScopeAsync();
        var id = (await stack.Writer().WriteAsync(Request(scope), default)).ArtifactId!.Value;
        var settings = new SqlArtifactSettingsStore(ConnectionString);
        Assert.Equal(30, await settings.GetRetentionDaysAsync(scope.TenantId, default));

        stack.Time = new OffsetTimeProvider(TimeSpan.FromDays(2));
        Assert.NotNull(await stack.Reader().FindReadableAsync(scope.TenantId, id, default));

        await settings.SetRetentionDaysAsync(scope.TenantId, scope.UserId, 1, default);
        Assert.Null(await stack.Reader().FindReadableAsync(scope.TenantId, id, default));
        await stack.Purge().PurgeOnceAsync(100000, default);
        Assert.Equal("Deleted", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", id)));
        Assert.Empty(Directory.EnumerateFiles(stack.Root, "*.bin", SearchOption.AllDirectories));
        await Assert.ThrowsAnyAsync<Exception>(() => settings.SetRetentionDaysAsync(scope.TenantId, scope.UserId, 0, default));
        await Assert.ThrowsAnyAsync<Exception>(() => settings.SetRetentionDaysAsync(scope.TenantId, scope.UserId, 366, default));
    }

    /// <summary>C48: the audit table is append only for the app role: a user in app_role can insert but UPDATE and DELETE are denied (direct SQL).</summary>
    [Fact]
    public async Task AccessLog_IsAppendOnlyForTheAppRole()
    {
        using var stack = new ArtifactStack();
        var scope = await NewScopeAsync();
        var id = (await stack.Writer().WriteAsync(Request(scope), default)).ArtifactId!.Value;
        var user = "t_audit_" + Guid.NewGuid().ToString("N")[..8];
        await ExecAsync($"CREATE USER [{user}] WITHOUT LOGIN; ALTER ROLE app_role ADD MEMBER [{user}];");
        try
        {
            await ExecAsync($"EXECUTE AS USER = '{user}'; INSERT INTO artifacts.ArtifactAccessLog (ArtifactId, TenantId, UserId, Outcome) VALUES (@A, @T, @U, N'Granted'); REVERT;", ("@A", id), ("@T", scope.TenantId), ("@U", scope.UserId));
            var update = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => ExecAsync($"EXECUTE AS USER = '{user}'; UPDATE artifacts.ArtifactAccessLog SET Outcome = N'Denied' WHERE ArtifactId = @A; REVERT;", ("@A", id)));
            var delete = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => ExecAsync($"EXECUTE AS USER = '{user}'; DELETE artifacts.ArtifactAccessLog WHERE ArtifactId = @A; REVERT;", ("@A", id)));
            Assert.Equal(229, update.Number);
            Assert.Equal(229, delete.Number);
        }
        finally
        {
            await ExecAsync($"BEGIN TRY REVERT; END TRY BEGIN CATCH END CATCH; ALTER ROLE app_role DROP MEMBER [{user}]; DROP USER [{user}];");
        }
    }
}
