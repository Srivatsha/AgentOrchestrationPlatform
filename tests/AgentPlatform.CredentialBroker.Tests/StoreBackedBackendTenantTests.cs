// File: StoreBackedBackendTenantTests.cs
// The Broker's StoreBackedSecretBackend (the real class, over a fake vault that is both a static store and a lease store) and the tenant, role-name and
// lifetime rules of build-connector-credentials:
//   * E1 / VS-11 (a)(b): every static secret name and every dynamic role is resolved from (tenant, target type, scope name). Tenant A and tenant B with
//     IDENTICAL scope names never share a secret or a role, on the static path (the real Development secret store) and on the dynamic path.
//   * Role-name injectivity: the role  t<32 hex>_<target>_<scope>  is unique per triple, matches Vault's role-name pattern, and names that could break
//     the separator rule are refused before any vault call.
//   * VS-11 (c): the lease life is min(vault grant, requested TTL) on both paths, and the Broker's maximum clamps a huge request (shown through the real
//     CredentialBrokerService); a grant with no life or no credential is revoked, not leaked.
//   * E2: the static value becomes named fields (a JSON object) or {"value": text}; nothing printable carries it.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Domain;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Tenant binding, role names, lifetimes and secret fields of the store-backed backend.</summary>
public sealed class StoreBackedBackendTenantTests
{
    private static readonly TenantId TenantA = new(Guid.Parse("aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa"));
    private static readonly TenantId TenantB = new(Guid.Parse("bbbbbbbb-2222-4222-8222-bbbbbbbbbbbb"));
    private static readonly CredentialScope Scope = new("Salesforce", "Read-Only");

    private static StoreBackedSecretBackend Backend(FakeLeaseVault vault, bool leases) =>
        leases ? new StoreBackedSecretBackend(vault, TimeProvider.System, vault) : new StoreBackedSecretBackend(new StaticOnly(vault), TimeProvider.System);

    // ---- role names ----

    /// <summary>The role has the documented shape and matches Vault's role-name pattern, whatever the case of the scope.</summary>
    [Fact]
    public void RoleName_HasTheDocumentedShape_AndIsAValidVaultRole()
    {
        var role = StoreBackedSecretBackend.RoleName(TenantA, "Salesforce", "Read-Only");

        Assert.Equal("taaaaaaaa111141118111aaaaaaaaaaaa_salesforce_read-only", role);
        Assert.Matches("^t[0-9a-f]{32}_[a-z0-9-]+_[a-z0-9-]+$", role);
        Assert.Matches(@"^\w(([\w\-.]+)?\w)?$", role); // Vault's GenericNameRegex for a role name
    }

    /// <summary>Different (tenant, target, scope) triples never give the same role, including triples whose parts would run together without a separator.</summary>
    [Fact]
    public void RoleName_IsInjective_OverTenantTargetAndScope()
    {
        var tenants = new[] { TenantA, TenantB, new TenantId(Guid.Parse("aaaaaaaa-1111-4111-8111-aaaaaaaaaaab")) };
        var names = new[] { "a", "b", "a-b", "b-a", "ab", "a-b-c", "x1", "1x", "read", "read-only", "readonly", "t", "t-a" };
        var roles = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var tenant in tenants)
        {
            foreach (var target in names)
            {
                foreach (var scope in names)
                {
                    roles.Add(StoreBackedSecretBackend.RoleName(tenant, target, scope));
                    count++;
                }
            }
        }

        Assert.Equal(count, roles.Count);
    }

    /// <summary>The same scope name in two tenants gives two roles; the static names differ the same way.</summary>
    [Fact]
    public void SameScopeName_InTwoTenants_GivesTwoRolesAndTwoStaticNames()
    {
        Assert.NotEqual(StoreBackedSecretBackend.RoleName(TenantA, "x", "y"), StoreBackedSecretBackend.RoleName(TenantB, "x", "y"));
        Assert.Equal("credentials/aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa/salesforce/read-only", StoreBackedSecretBackend.StaticSecretName(TenantA, "Salesforce", "Read-Only").Value);
        Assert.NotEqual(StoreBackedSecretBackend.StaticSecretName(TenantA, "x", "y"), StoreBackedSecretBackend.StaticSecretName(TenantB, "x", "y"));
    }

    /// <summary>Names that contain the separator, a path character, a dot, a space or are too long are refused with no vault call.</summary>
    [Theory]
    [InlineData("a_b", "scope")]
    [InlineData("target", "a_b")]
    [InlineData("a.b", "scope")]
    [InlineData("target", "a/b")]
    [InlineData("target", "../etc")]
    [InlineData("target", "has space")]
    [InlineData("target", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("target", "-leading")]
    [InlineData("target", "trailing-")]
    [InlineData("target", "Key")]
    [InlineData("Kelvin", "scope")]
    [InlineData("target", "café")]
    public async Task UnsafeNames_AreRefused_WithNoVaultCall(string target, string scope)
    {
        var vault = new FakeLeaseVault();

        await Assert.ThrowsAsync<ArgumentException>(() => Backend(vault, leases: true).IssueAsync(TenantA, SafeScope(target, scope), TimeSpan.FromMinutes(5)));
        await Assert.ThrowsAsync<ArgumentException>(() => Backend(vault, leases: false).IssueAsync(TenantA, SafeScope(target, scope), TimeSpan.FromMinutes(5)));

        Assert.Empty(vault.IssuedRoles);
    }

    private static CredentialScope SafeScope(string target, string scope) => new(target, scope);

    // ---- dynamic path ----

    /// <summary>Dynamic path: two tenants with identical scope names lease through two different roles and receive their own credentials.</summary>
    [Fact]
    public async Task DynamicPath_TwoTenants_SameScopeName_GetTheirOwnRoleAndCredential()
    {
        var vault = new FakeLeaseVault();
        vault.PutRole(StoreBackedSecretBackend.RoleName(TenantA, "salesforce", "read-only"), new Dictionary<string, string> { ["username"] = "user-a", ["password"] = "pw-a" });
        vault.PutRole(StoreBackedSecretBackend.RoleName(TenantB, "salesforce", "read-only"), new Dictionary<string, string> { ["username"] = "user-b", ["password"] = "pw-b" });
        var backend = Backend(vault, leases: true);

        var a = await backend.IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5));
        var b = await backend.IssueAsync(TenantB, Scope, TimeSpan.FromMinutes(5));

        Assert.Equal("user-a", a.Secret!.Reveal()["username"]);
        Assert.Equal("user-b", b.Secret!.Reveal()["username"]);
        Assert.Equal(2, vault.IssuedRoles.Distinct().Count());
        Assert.Contains(TenantA.Value.ToString("N"), vault.IssuedRoles.First());
        Assert.Contains(TenantB.Value.ToString("N"), vault.IssuedRoles.Last());
        Assert.Equal(TenantA, a.TenantId);
        Assert.Equal(TenantB, b.TenantId);
    }

    /// <summary>Dynamic path: tenant B can not revoke tenant A's lease. A lease object claiming tenant B but carrying A's backend lease id is refused by the role rule, with no revoke at the vault.</summary>
    [Fact]
    public async Task DynamicPath_ARevokeUnderTheOtherTenantsRole_IsRefused()
    {
        var vault = new FakeLeaseVault();
        var backend = Backend(vault, leases: true);
        var a = await backend.IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5));

        var forged = new AgentPlatform.CredentialBroker.Domain.Entities.CredentialLease(Guid.NewGuid(), Scope, a.BackendLeaseId, a.IssuedAt, a.ExpiresAt);
        forged.AssociateTenant(TenantB);

        await Assert.ThrowsAsync<SecretAccessDeniedException>(() => backend.RevokeAsync(forged));
        Assert.Empty(vault.RevokedLeaseIds);

        await backend.RevokeAsync(a);
        Assert.Equal(new[] { a.BackendLeaseId }, vault.RevokedLeaseIds.ToArray());
    }

    /// <summary>A lease without its tenant can not be revoked (the role can not be rebuilt).</summary>
    [Fact]
    public async Task DynamicPath_ALeaseWithoutATenant_CannotBeRevoked()
    {
        var vault = new FakeLeaseVault();
        var backend = Backend(vault, leases: true);
        var a = await backend.IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5));
        var noTenant = new AgentPlatform.CredentialBroker.Domain.Entities.CredentialLease(Guid.NewGuid(), Scope, a.BackendLeaseId, a.IssuedAt, a.ExpiresAt);

        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.RevokeAsync(noTenant));
    }

    /// <summary>VS-11 (c), dynamic: the lease life is the SHORTER of the vault's grant and the request.</summary>
    [Theory]
    [InlineData(86_400, 600, 600)]
    [InlineData(120, 600, 120)]
    public async Task DynamicPath_LifeIsTheShorterOfGrantAndRequest(int grantSeconds, int requestSeconds, int expectedSeconds)
    {
        var vault = new FakeLeaseVault { GrantedLifetime = TimeSpan.FromSeconds(grantSeconds) };

        var lease = await Backend(vault, leases: true).IssueAsync(TenantA, Scope, TimeSpan.FromSeconds(requestSeconds));

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), lease.ExpiresAt - lease.IssuedAt);
    }

    /// <summary>A grant with no life, or with no credential fields, is revoked at the vault and refused: no orphan lease, no empty credential.</summary>
    [Theory]
    [InlineData(true, 60)]
    [InlineData(false, 0)]
    public async Task DynamicPath_AnUnusableGrant_IsRevoked_AndRefused(bool omitFields, int grantSeconds)
    {
        var vault = new FakeLeaseVault { OmitFields = omitFields, GrantedLifetime = TimeSpan.FromSeconds(grantSeconds) };

        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => Backend(vault, leases: true).IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5)));

        Assert.Single(vault.RevokedLeaseIds);
    }

    /// <summary>
    /// VS-11 (c) end to end through the real service: a caller asking for a day, over a vault granting a day, ends with a lease and a stored expiry no
    /// longer than the Broker's maximum, on BOTH the dynamic and the static path.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BrokerMaximum_ClampsTheLease_OnBothPaths(bool dynamicPath)
    {
        var vault = new FakeLeaseVault { GrantedLifetime = TimeSpan.FromDays(1) };
        vault.PutSecret(StoreBackedSecretBackend.StaticSecretName(TenantA, "salesforce", "read-only").Value, "static-secret");
        var leases = new FakeLeaseStore();
        var options = new CredentialBrokerPolicyOptions { DefaultTtl = TimeSpan.FromMinutes(5), MaxTtl = TimeSpan.FromMinutes(10) };
        var broker = new CredentialBrokerService(
            new AllowAll(), Backend(vault, dynamicPath), leases, new FakeAuditLogger(), new FakeBrokerAuditTrail(), options, TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);
        var request = new CredentialRequest(new RunId(Guid.NewGuid()), Scope, new BrokerCaller("agent-runner", TenantA), TimeSpan.FromDays(1));

        var lease = await broker.RequestAsync(request);

        Assert.True(lease.ExpiresAt - lease.IssuedAt <= TimeSpan.FromMinutes(10));
        Assert.True(leases.Records.Single().ExpiresAt - leases.Records.Single().IssuedAt <= TimeSpan.FromMinutes(10));
    }

    // ---- static path ----

    /// <summary>Static path over the REAL Development secret store: two tenants with identical scope names each get their own value; a tenant with no secret fails closed.</summary>
    [Fact]
    public async Task StaticPath_DevelopmentStore_TwoTenants_SameScopeName_NeverShareASecret()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"Secrets:Development:credentials/{TenantA.Value:D}/salesforce/read-only"] = "{\"apiKey\":\"key-a\"}",
            [$"Secrets:Development:credentials/{TenantB.Value:D}/salesforce/read-only"] = "plain-b",
        }).Build();
        var store = new DevelopmentSecretStore(config, isDevelopment: true, TimeProvider.System);
        var backend = new StoreBackedSecretBackend(store, TimeProvider.System);

        var a = await backend.IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5));
        var b = await backend.IssueAsync(TenantB, Scope, TimeSpan.FromMinutes(5));

        Assert.Equal("key-a", a.Secret!.Reveal()["apiKey"]);
        Assert.Equal("plain-b", b.Secret!.Reveal()["value"]);
        Assert.StartsWith("static:", a.BackendLeaseId);
        await Assert.ThrowsAsync<AgentPlatform.CredentialBroker.Domain.Exceptions.LoginNotInVaultException>(() => backend.IssueAsync(new TenantId(Guid.NewGuid()), Scope, TimeSpan.FromMinutes(5)));
    }

    /// <summary>A static value becomes named fields (a flat JSON object) or {"value": text}; an empty or nested object fails closed; text that only starts with a brace stays text.</summary>
    [Theory]
    [InlineData("{\"username\":\"u\",\"password\":\"p\"}", "username", "u")]
    [InlineData("{\"port\":5432,\"tls\":true}", "port", "5432")]
    [InlineData("just-a-key", "value", "just-a-key")]
    [InlineData("{not json", "value", "{not json")]
    public async Task StaticValue_BecomesNamedFields(string stored, string field, string expected)
    {
        var vault = new FakeLeaseVault();
        vault.PutSecret(StoreBackedSecretBackend.StaticSecretName(TenantA, "salesforce", "read-only").Value, stored);

        var lease = await Backend(vault, leases: false).IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5));

        Assert.Equal(expected, lease.Secret!.Reveal()[field]);
    }

    /// <summary>An empty object and a nested value are not deliverable credentials: fail closed.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"a\":{\"b\":1}}")]
    [InlineData("{\"a\":[1]}")]
    [InlineData("{\"a\":null}")]
    public async Task StaticValue_ThatCannotBeDelivered_FailsClosed(string stored)
    {
        var vault = new FakeLeaseVault();
        vault.PutSecret(StoreBackedSecretBackend.StaticSecretName(TenantA, "salesforce", "read-only").Value, stored);

        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => Backend(vault, leases: false).IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5)));
    }

    /// <summary>Static path: the lease life is exactly the requested TTL (nothing to clamp against at a static vault; the Broker already clamped the request).</summary>
    [Fact]
    public async Task StaticPath_LifeIsTheRequestedTtl_AndRevokeIsANoOp()
    {
        var vault = new FakeLeaseVault();
        vault.PutSecret(StoreBackedSecretBackend.StaticSecretName(TenantA, "salesforce", "read-only").Value, "s");
        var backend = Backend(vault, leases: false);

        var lease = await backend.IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(7));
        await backend.RevokeAsync(lease);

        Assert.Equal(TimeSpan.FromMinutes(7), lease.ExpiresAt - lease.IssuedAt);
        Assert.Empty(vault.RevokedLeaseIds);
    }

    /// <summary>The secret object, its lease and the secret fields print as redacted markers.</summary>
    [Fact]
    public async Task TheSecretFields_NeverPrint()
    {
        var vault = new FakeLeaseVault();
        vault.PutSecret(StoreBackedSecretBackend.StaticSecretName(TenantA, "salesforce", "read-only").Value, "{\"apiKey\":\"VERY-SECRET-VALUE\"}");

        var lease = await Backend(vault, leases: false).IssueAsync(TenantA, Scope, TimeSpan.FromMinutes(5));

        Assert.DoesNotContain("VERY-SECRET-VALUE", lease.Secret!.ToString());
        Assert.DoesNotContain("VERY-SECRET-VALUE", lease.ToString());
        Assert.DoesNotContain("VERY-SECRET-VALUE", new SecretFields(lease.Secret.Reveal()).ToString());
        Assert.DoesNotContain("VERY-SECRET-VALUE", System.Text.Json.JsonSerializer.Serialize(lease.Secret));
        Assert.Matches("redacted", lease.Secret.ToString());
    }

    /// <summary>A store that offers only static reads (no lease capability), so the static path is chosen.</summary>
    private sealed class StaticOnly : Secrets.Application.ISecretStore
    {
        private readonly FakeLeaseVault _inner;

        public StaticOnly(FakeLeaseVault inner) => _inner = inner;

        public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct) => _inner.GetAsync(name, ct);

        public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct) => _inner.GetVersionAsync(name, version, ct);

        public Task<IReadOnlyList<Secrets.Application.SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct) => _inner.ListVersionsAsync(name, ct);
    }

    private sealed class AllowAll : Application.Interfaces.IPolicyEvaluator
    {
        public Task<PolicyDecision> EvaluateAsync(CredentialRequest request) => Task.FromResult(PolicyDecision.Allow("allowed"));
    }
}
