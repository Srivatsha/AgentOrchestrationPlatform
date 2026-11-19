// File: AdapterBehaviourTests.cs
// Behaviour of each REAL adapter beyond the shared contract, against the recorded-style fakes: HashiCorp Kubernetes and AppRole login,
// re-login when the token expires, dynamic leases; Azure managed identity (IMDS and IDENTITY_ENDPOINT) and workload identity federation (a
// client assertion and never a client secret), token caching, name flattening; Conjur JWT and Development API key authentication.

using System.Net;
using AgentPlatform.Secrets.Adapters.AzureKeyVault;
using AgentPlatform.Secrets.Adapters.CyberArkConjur;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Tests;

/// <summary>HashiCorp adapter behaviour.</summary>
public sealed class HashiCorpAdapterBehaviourTests
{
    private static string TempFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), "secrets-test-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, content);
        return path;
    }

    private static HashiCorpVaultSecretStore Kubernetes(FakeHashiCorp fake, ManualTime? time = null, string? @namespace = null) =>
        new(new HttpClient(fake), new HashiCorpVaultOptions { Address = "https://vault.test", AuthMethod = "Kubernetes", Role = "platform", JwtPath = TempFile("sa-jwt"), Namespace = @namespace },
            false, time ?? new ManualTime(), TimeSpan.FromSeconds(5));

    /// <summary>Kubernetes auth logs in once, reuses the client token, and logs in again when Vault says the token expired.</summary>
    [Fact]
    public async Task KubernetesAuth_LogsIn_ReusesTheToken_AndReLogsInOnExpiry()
    {
        var fake = new FakeHashiCorp();
        fake.Put("a/one", "v1");
        var store = Kubernetes(fake);
        Assert.Equal("v1", (await store.GetAsync(new SecretName("a/one"), default)).Reveal());
        Assert.Equal("v1", (await store.GetAsync(new SecretName("a/one"), default)).Reveal());
        Assert.Equal(1, fake.Logins);

        fake.ExpireToken();
        Assert.Equal("v1", (await store.GetAsync(new SecretName("a/one"), default)).Reveal());
        Assert.Equal(2, fake.Logins);
    }

    /// <summary>The client token is renewed by logging in again shortly before its lease ends.</summary>
    [Fact]
    public async Task TheClientToken_IsRefreshedBeforeItsLeaseEnds()
    {
        var fake = new FakeHashiCorp();
        fake.Put("a/one", "v1");
        var time = new ManualTime();
        var store = Kubernetes(fake, time);
        await store.GetAsync(new SecretName("a/one"), default);
        time.Advance(TimeSpan.FromSeconds(79)); // the fake grants 100 s; valid for 80 percent
        await store.GetAsync(new SecretName("a/one"), default);
        Assert.Equal(1, fake.Logins);
        time.Advance(TimeSpan.FromSeconds(2));
        await store.GetAsync(new SecretName("a/one"), default);
        Assert.Equal(2, fake.Logins);
    }

    /// <summary>A refused login is an access-denied failure, an unreadable credential file is an unavailable one, and neither names the file.</summary>
    [Fact]
    public async Task LoginFailures_AreTyped()
    {
        var missingFile = Path.Combine(Path.GetTempPath(), "no-such-file-" + Guid.NewGuid().ToString("N"));
        var store = new HashiCorpVaultSecretStore(
            new HttpClient(new FakeHashiCorp()), new HashiCorpVaultOptions { Address = "https://vault.test", AuthMethod = "AppRole", RoleId = "r", SecretIdPath = missingFile },
            false, TimeProvider.System, TimeSpan.FromSeconds(5));
        var ex = await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => store.GetAsync(new SecretName("a/one"), default));
        Assert.DoesNotContain(missingFile, ex.Message);
    }

    /// <summary>AppRole reads the secret id from the mounted file.</summary>
    [Fact]
    public async Task AppRole_ReadsTheSecretIdFromAFile()
    {
        var fake = new FakeHashiCorp();
        fake.Put("a/one", "v1");
        var store = new HashiCorpVaultSecretStore(
            new HttpClient(fake), new HashiCorpVaultOptions { Address = "https://vault.test", AuthMethod = "AppRole", RoleId = "role-1", SecretIdPath = TempFile("sid-1\n") },
            false, TimeProvider.System, TimeSpan.FromSeconds(5));
        Assert.Equal("v1", (await store.GetAsync(new SecretName("a/one"), default)).Reveal());
        Assert.Contains(fake.Requests, r => r.Contains("/v1/auth/approle/login"));
    }

    /// <summary>The version metadata comes back: label and creation time.</summary>
    [Fact]
    public async Task Value_CarriesVersionAndRotationTime()
    {
        var fake = new FakeHashiCorp();
        fake.Put("a/one", "v1");
        fake.Put("a/one", "v2");
        var store = Kubernetes(fake);
        var value = await store.GetAsync(new SecretName("a/one"), default);
        Assert.Equal("2", value.Version);
        Assert.NotNull(value.RotatedAt);
        var listed = await store.ListVersionsAsync(new SecretName("a/one"), default);
        Assert.Equal(new[] { "2", "1" }, listed.Select(v => v.Version).ToArray());
        await Assert.ThrowsAsync<SecretNotFoundException>(() => store.GetVersionAsync(new SecretName("a/one"), "not-a-number", default));
    }

    /// <summary>Dynamic leases: issue returns the id and granted lifetime without reading the credential; revoke calls Vault.</summary>
    [Fact]
    public async Task Leases_AreIssuedAndRevoked()
    {
        var fake = new FakeHashiCorp { GrantedLeaseSeconds = 120 };
        var store = Kubernetes(fake);
        var grant = await ((ISecretLeaseStore)store).IssueLeaseAsync("db", "read-only", default);
        Assert.Equal(TimeSpan.FromSeconds(120), grant.Lifetime);
        Assert.StartsWith("database/creds/read-only/", grant.LeaseId);
        await ((ISecretLeaseStore)store).RevokeLeaseAsync("read-only", grant.LeaseId, default);
        Assert.Equal(new[] { grant.LeaseId }, fake.RevokedLeases.ToArray());

        fake.Mode = VaultMode.Deny;
        await Assert.ThrowsAsync<SecretAccessDeniedException>(() => ((ISecretLeaseStore)store).IssueLeaseAsync("db", "read-only", default));
    }

    /// <summary>
    /// A lease response whose data cannot be delivered (a nested value, an empty object, or no data object) still returns the grant with null fields and the
    /// lease id intact, so the Broker can revoke the lease instead of orphaning it; a flat object is delivered.
    /// </summary>
    /// <param name="dataJson">The raw "data" member ("" leaves it out).</param>
    /// <param name="delivered">Whether fields are expected.</param>
    [Theory]
    [InlineData("{\"username\":\"u\",\"nested\":{\"a\":\"b\"}}", false)]
    [InlineData("{}", false)]
    [InlineData("", false)]
    [InlineData("[1,2]", false)]
    [InlineData("{\"username\":\"u\",\"password\":\"p\",\"ttl\":5}", true)]
    public async Task LeaseData_ThatCannotBeDelivered_StillReturnsTheGrantWithItsLeaseId(string dataJson, bool delivered)
    {
        var fake = new FakeHashiCorp { LeaseDataJson = dataJson };
        var store = Kubernetes(fake);

        var grant = await ((ISecretLeaseStore)store).IssueLeaseAsync("db", "read-only", default);

        Assert.StartsWith("database/creds/read-only/", grant.LeaseId);
        Assert.Equal(delivered, grant.Fields is not null);
        await ((ISecretLeaseStore)store).RevokeLeaseAsync("read-only", grant.LeaseId, default);
        Assert.Equal(new[] { grant.LeaseId }, fake.RevokedLeases.ToArray());
    }

    /// <summary>A role with unsafe characters is escaped in the URL, not interpreted as path.</summary>
    [Fact]
    public async Task LeaseRole_IsEscaped()
    {
        var fake = new FakeHashiCorp();
        var store = Kubernetes(fake);
        _ = await ((ISecretLeaseStore)store).IssueLeaseAsync("db", "../sys/seal", default);
        Assert.DoesNotContain(fake.Requests, r => r.Contains("/sys/seal"));
        Assert.Contains(fake.Requests, r => r.Contains("creds/..%2Fsys%2Fseal") || r.Contains("creds/..%2fsys%2fseal"));
    }
}

/// <summary>Azure Key Vault adapter behaviour.</summary>
public sealed class AzureAdapterBehaviourTests
{
    private static AzureKeyVaultSecretStore Create(FakeAzure fake, Dictionary<string, string?>? env = null, string prefix = "") =>
        new(new HttpClient(fake), new AzureKeyVaultOptions { VaultName = "platform-vault", PathPrefix = prefix }, k => env is not null && env.TryGetValue(k, out var v) ? v : null,
            TimeProvider.System, TimeSpan.FromSeconds(5));

    /// <summary>Without any identity environment the adapter uses IMDS (managed identity) once and caches the token.</summary>
    [Fact]
    public async Task ManagedIdentity_UsesImds_AndCachesTheToken()
    {
        var fake = new FakeAzure();
        fake.Put("artifacts/kek-ring", "ring");
        var store = Create(fake);
        await store.GetAsync(new SecretName("artifacts/kek-ring"), default);
        await store.GetAsync(new SecretName("artifacts/kek-ring"), default);
        var token = Assert.Single(fake.TokenRequests);
        Assert.Contains("169.254.169.254", token);
        Assert.Contains("resource=https%3A%2F%2Fvault.azure.net", token);
    }

    /// <summary>With IDENTITY_ENDPOINT set (App Service and container hosts) that endpoint is used.</summary>
    [Fact]
    public async Task ManagedIdentity_UsesIdentityEndpoint_WhenSet()
    {
        var fake = new FakeAzure();
        fake.Put("a/b", "x");
        var store = Create(fake, new Dictionary<string, string?> { ["IDENTITY_ENDPOINT"] = "http://127.0.0.1:42356/msi/token", ["IDENTITY_HEADER"] = "hdr" });
        await store.GetAsync(new SecretName("a/b"), default);
        Assert.Contains("127.0.0.1:42356/msi/token", Assert.Single(fake.TokenRequests));
    }

    /// <summary>Workload identity federation exchanges a client assertion and never sends a client secret.</summary>
    [Fact]
    public async Task WorkloadIdentity_UsesAClientAssertion_NeverAClientSecret()
    {
        var jwt = Path.Combine(Path.GetTempPath(), "fed-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(jwt, "federated-jwt-value");
        var fake = new FakeAzure();
        fake.Put("a/b", "x");
        var store = Create(fake, new Dictionary<string, string?>
        {
            ["AZURE_FEDERATED_TOKEN_FILE"] = jwt, ["AZURE_CLIENT_ID"] = "client-guid", ["AZURE_TENANT_ID"] = "tenant-guid",
        });
        await store.GetAsync(new SecretName("a/b"), default);
        Assert.Contains("login.microsoftonline.com/tenant-guid/oauth2/v2.0/token", Assert.Single(fake.TokenRequests));
        Assert.Contains("client_assertion=federated-jwt-value", fake.LastTokenForm);
        Assert.Contains("client_assertion_type=urn%3Aietf%3Aparams%3Aoauth%3Aclient-assertion-type%3Ajwt-bearer", fake.LastTokenForm);
        Assert.Contains("grant_type=client_credentials", fake.LastTokenForm);
        Assert.DoesNotContain("client_secret", fake.LastTokenForm);
    }

    /// <summary>A token that Key Vault rejects is re-acquired once.</summary>
    [Fact]
    public async Task ARejectedToken_IsReacquiredOnce()
    {
        var fake = new FakeAzure();
        fake.Put("a/b", "x");
        var flaky = new RejectFirstDataCall(fake); // the first data call answers 401, as an expired token would
        var store = new AzureKeyVaultSecretStore(new HttpClient(flaky), new AzureKeyVaultOptions { VaultName = "platform-vault" }, _ => null, TimeProvider.System, TimeSpan.FromSeconds(5));
        Assert.Equal("x", (await store.GetAsync(new SecretName("a/b"), default)).Reveal());
        Assert.Equal(2, fake.TokenRequests.Count); // the initial token and exactly one re-acquisition
    }

    private sealed class RejectFirstDataCall : DelegatingHandler
    {
        private bool _rejected;

        public RejectFirstDataCall(HttpMessageHandler inner) : base(inner)
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!_rejected && request.RequestUri!.AbsolutePath.StartsWith("/secrets/", StringComparison.Ordinal))
            {
                _rejected = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Logical names are flattened ("/" to "-") under the optional prefix.</summary>
    [Fact]
    public async Task Names_AreFlattened_UnderThePrefix()
    {
        var fake = new FakeAzure();
        fake.Put("ap-artifacts/kek-ring", "ring"); // stored under the flattened physical name "ap-artifacts-kek-ring"
        var store = Create(fake, prefix: "ap");
        Assert.Equal("ring", (await store.GetAsync(new SecretName("artifacts/kek-ring"), default)).Reveal());
        Assert.Contains(fake.Requests, r => r.Contains("/secrets/ap-artifacts-kek-ring?api-version=7.4"));
    }

    /// <summary>The version label is the Key Vault version id and an older version is read by it.</summary>
    [Fact]
    public async Task Versions_UseTheKeyVaultVersionId()
    {
        var fake = new FakeAzure();
        fake.Put("a/b", "first");
        fake.Put("a/b", "second");
        var store = Create(fake);
        var current = await store.GetAsync(new SecretName("a/b"), default);
        Assert.Equal(FakeAzure.VersionId(2), current.Version);
        Assert.Equal("first", (await store.GetVersionAsync(new SecretName("a/b"), FakeAzure.VersionId(1), default)).Reveal());
        await Assert.ThrowsAsync<SecretNotFoundException>(() => store.GetVersionAsync(new SecretName("a/b"), "../../x", default));
    }
}

/// <summary>Conjur adapter behaviour.</summary>
public sealed class ConjurAdapterBehaviourTests
{
    /// <summary>The JWT authenticator posts the workload JWT, the token is reused, and the variable id is URL-encoded under the prefix.</summary>
    [Fact]
    public async Task JwtAuthenticator_PostsTheWorkloadJwt_AndReusesTheToken()
    {
        var jwt = Path.Combine(Path.GetTempPath(), "cj-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(jwt, "workload-jwt-value\n");
        var fake = new FakeConjur();
        fake.Put("a/b", "x");
        var store = new ConjurSecretStore(new HttpClient(fake),
            new ConjurOptions { ApplianceUrl = "https://conjur.test", ServiceId = "k8s", HostId = "host/agentplatform/runner", JwtPath = jwt }, false, TimeProvider.System, TimeSpan.FromSeconds(5));
        Assert.Equal("x", (await store.GetAsync(new SecretName("a/b"), default)).Reveal());
        await store.GetAsync(new SecretName("a/b"), default);
        Assert.Equal(1, fake.Authentications);
        Assert.Equal("jwt=workload-jwt-value", fake.LastAuthBody);
        Assert.Contains(fake.Requests, r => r.Contains("POST /authn-jwt/k8s/default/host%2Fagentplatform%2Frunner/authenticate"));
        Assert.Contains(fake.Requests, r => r.Contains("GET /secrets/default/variable/agentplatform%2Fa%2Fb"));
    }

    /// <summary>API key authentication works in Development only and posts the key to the authn endpoint.</summary>
    [Fact]
    public async Task ApiKey_IsADevelopmentOnlyPath()
    {
        var fake = new FakeConjur();
        fake.Put("a/b", "x");
        var store = new ConjurSecretStore(new HttpClient(fake),
            new ConjurOptions { ApplianceUrl = "http://127.0.0.1:8080", Authenticator = "ApiKey", ApiKey = "dev-api-key", HostId = "admin" }, true, TimeProvider.System, TimeSpan.FromSeconds(5));
        Assert.Equal("x", (await store.GetAsync(new SecretName("a/b"), default)).Reveal());
        Assert.Equal("dev-api-key", fake.LastAuthBody);
        Assert.Contains(fake.Requests, r => r.Contains("POST /authn/default/admin/authenticate"));
    }

    /// <summary>The current version label and older versions come from the variable resource.</summary>
    [Fact]
    public async Task Versions_ComeFromTheVariableResource()
    {
        var jwt = Path.Combine(Path.GetTempPath(), "cj-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(jwt, "j");
        var fake = new FakeConjur();
        fake.Put("a/b", "one");
        fake.Put("a/b", "two");
        var store = new ConjurSecretStore(new HttpClient(fake),
            new ConjurOptions { ApplianceUrl = "https://conjur.test", ServiceId = "k8s", HostId = "host/x", JwtPath = jwt }, false, TimeProvider.System, TimeSpan.FromSeconds(5));
        var current = await store.GetAsync(new SecretName("a/b"), default);
        Assert.Equal("2", current.Version);
        Assert.Equal("one", (await store.GetVersionAsync(new SecretName("a/b"), "1", default)).Reveal());
        Assert.Equal(new[] { "2", "1" }, (await store.ListVersionsAsync(new SecretName("a/b"), default)).Select(v => v.Version).ToArray());
    }
}
