// File: SecurityReviewFixTests.cs
// build-vault-secrets, revision cycle 1: one test group per Security Engineer finding that is closed in code, each against the REAL class:
//   VS-02  AddBrokerSecretStore refuses a Broker path prefix equal to the platform prefix outside Development.
//   VS-03  Conjur never labels a value "latest": a hash label when metadata is refused, a retry when a rotation lands between the reads.
//   VS-05  the production guard's new rules (any *ConnectionString, new name endings, PEM private key values, numbered array entries).
//   VS-06  the vault client never follows a redirect (the Vault token header is not forwarded), proven over real loopback sockets.
//   VS-09  Azure Authority must be https outside Development.
//   VS-14  adapter response bodies are capped.
//   VS-16  SecretName.ToString() is redacted.
// (VS-01, the Broker revoke refusal, is in BrokerAndConsumerTests; VS-04, the overlay order, is a Credential Broker host test.)

using System.Net;
using System.Net.Sockets;
using System.Text;
using AgentPlatform.Secrets.Adapters.AzureKeyVault;
using AgentPlatform.Secrets.Adapters.CyberArkConjur;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.Secrets.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.Secrets.Tests;

/// <summary>VS-02: the Broker's path prefix must differ from the platform's outside Development.</summary>
public sealed class BrokerPrefixSeparationTests
{
    private static (string, string?)[] Hashi(params (string, string?)[] extra) =>
        new (string, string?)[] { ("Secrets:Provider", "HashiCorp"), ("Secrets:HashiCorp:Address", "https://vault.test"), ("Secrets:HashiCorp:Role", "broker") }.Concat(extra).ToArray();

    /// <summary>With no Broker override (or an equal one) production refuses; a different prefix is accepted; Development is not restricted.</summary>
    [Fact]
    public void AddBrokerSecretStore_RefusesAnEqualPrefix_OutsideDevelopment()
    {
        var prod = new FakeEnvironment("Production");
        var ex = Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddBrokerSecretStore(TestData.Config(Hashi()), prod));
        Assert.Contains("own vault path prefix", ex.Message);
        Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddBrokerSecretStore(
            TestData.Config(Hashi(("Secrets:HashiCorp:PathPrefix", "Platform"), ("Secrets:Broker:HashiCorp:PathPrefix", "/platform/"))), prod));

        var ok = new ServiceCollection().AddBrokerSecretStore(TestData.Config(Hashi(("Secrets:Broker:HashiCorp:PathPrefix", "broker-credentials"))), prod);
        Assert.Contains(ok, d => d.ServiceType == typeof(AgentPlatform.Secrets.Application.ISecretStore));

        var dev = new ServiceCollection().AddBrokerSecretStore(TestData.Config(Hashi()), new FakeEnvironment("Development"));
        Assert.Contains(dev, d => d.ServiceType == typeof(AgentPlatform.Secrets.Application.ISecretStore));
    }

    /// <summary>The same rule holds for the Azure and Conjur prefixes.</summary>
    [Fact]
    public void AddBrokerSecretStore_RefusesAnEqualPrefix_ForAzureAndConjur()
    {
        var prod = new FakeEnvironment("Production");
        Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddBrokerSecretStore(
            TestData.Config(("Secrets:Provider", "AzureKeyVault"), ("Secrets:AzureKeyVault:VaultName", "v1"), ("Secrets:AzureKeyVault:PathPrefix", "ap")), prod));
        Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddBrokerSecretStore(
            TestData.Config(("Secrets:Provider", "CyberArkConjur"), ("Secrets:CyberArkConjur:ApplianceUrl", "https://c.test")), prod));
        _ = new ServiceCollection().AddBrokerSecretStore(
            TestData.Config(("Secrets:Provider", "AzureKeyVault"), ("Secrets:AzureKeyVault:VaultName", "v1"), ("Secrets:AzureKeyVault:PathPrefix", "ap"), ("Secrets:Broker:AzureKeyVault:PathPrefix", "brk")), prod);
    }
}

/// <summary>VS-03: Conjur version labels.</summary>
public sealed class ConjurVersionLabelTests
{
    private static ConjurSecretStore Store(HttpMessageHandler handler)
    {
        var jwt = Path.Combine(Path.GetTempPath(), "cj-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(jwt, "j");
        return new ConjurSecretStore(new HttpClient(handler),
            new ConjurOptions { ApplianceUrl = "https://conjur.test", ServiceId = "k8s", HostId = "host/x", JwtPath = jwt }, false, TimeProvider.System, TimeSpan.FromSeconds(5));
    }

    private sealed class Interceptor : DelegatingHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage?> _before;
        private readonly Action<HttpRequestMessage, HttpResponseMessage>? _after;

        public Interceptor(HttpMessageHandler inner, Func<HttpRequestMessage, HttpResponseMessage?> before, Action<HttpRequestMessage, HttpResponseMessage>? after = null) : base(inner)
        {
            _before = before;
            _after = after;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_before(request) is { } early)
            {
                return early;
            }

            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            _after?.Invoke(request, response);
            return response;
        }
    }

    /// <summary>A refused metadata read (403 on resources/) yields a hash label, never "latest", and a rotation changes it.</summary>
    [Fact]
    public async Task WhenMetadataIsRefused_TheLabelIsAValueHash_NotLatest()
    {
        var fake = new FakeConjur();
        fake.Put("a/b", "first-value");
        var store = Store(new Interceptor(fake, r => r.RequestUri!.AbsolutePath.StartsWith("/resources/", StringComparison.Ordinal) ? new HttpResponseMessage(HttpStatusCode.Forbidden) : null));

        var one = await store.GetAsync(new SecretName("a/b"), default);
        Assert.NotEqual("latest", one.Version);
        Assert.Matches("^sha256-[0-9a-f]{16}$", one.Version);
        Assert.DoesNotContain("first-value", one.Version);
        Assert.Equal("first-value", one.Reveal());
        Assert.Equal(one.Version, (await store.GetAsync(new SecretName("a/b"), default)).Version);

        fake.Put("a/b", "second-value");
        var two = await store.GetAsync(new SecretName("a/b"), default);
        Assert.NotEqual(one.Version, two.Version);
        Assert.Equal("second-value", two.Reveal());
    }

    /// <summary>A rotation between the metadata read and the value read is detected and the read retried, so the label belongs to the value.</summary>
    [Fact]
    public async Task ARotationBetweenTheReads_IsRetried()
    {
        var fake = new FakeConjur();
        fake.Put("a/b", "one");
        var rotated = false;
        var store = Store(new Interceptor(fake, _ => null, (request, _) =>
        {
            if (!rotated && request.RequestUri!.AbsolutePath.StartsWith("/secrets/", StringComparison.Ordinal))
            {
                rotated = true;
                fake.Put("a/b", "two"); // lands right after the first value read
            }
        }));

        var value = await store.GetAsync(new SecretName("a/b"), default);
        Assert.Equal("two", value.Reveal());
        Assert.Equal("2", value.Version);
    }
}

/// <summary>VS-05: the guard's widened rules.</summary>
public sealed class GuardWideningTests
{
    private static IReadOnlyList<string> Evaluate(params (string, string?)[] pairs) =>
        ProductionSecretGuard.Evaluate(TestData.Config(new[] { ("Secrets:Provider", (string?)"HashiCorp") }.Concat(pairs).ToArray()), false);

    /// <summary>Any setting ending ConnectionString gets the Password/Pwd rule, not only ConnectionStrings:*.</summary>
    [Theory]
    [InlineData("DurableTask:ConnectionString")]
    [InlineData("Some:Deep:AuditConnectionString")]
    public void ConnectionStringSuffix_IsChecked(string key)
    {
        var refused = Evaluate((key, "Server=db;Database=x;User Id=app;Password=hunter2;"));
        var line = Assert.Single(refused);
        Assert.Contains(key, line);
        Assert.DoesNotContain("hunter2", line);
        Assert.Single(Evaluate((key, "Server=db;Pwd=hunter2")));
        Assert.Empty(Evaluate((key, "Server=db;Database=x;Trusted_Connection=True;")));
    }

    /// <summary>The widened name endings are refused, their path and file forms are not.</summary>
    [Theory]
    [InlineData("Storage:AccountKey", true)]
    [InlineData("Auth:SigningKey", true)]
    [InlineData("Auth:SecretKey", true)]
    [InlineData("Cert:Passphrase", true)]
    [InlineData("Cloud:Credentials", true)]
    [InlineData("Auth:SigningKeyPath", false)]
    [InlineData("Cloud:CredentialsFile", false)]
    [InlineData("Cert:PassphraseFile", false)]
    public void NewNameEndings(string key, bool refused)
    {
        var violations = Evaluate((key, "some-value"));
        Assert.Equal(refused, violations.Count > 0);
        Assert.DoesNotContain("some-value", string.Join(" ", violations));
    }

    /// <summary>Any value holding a PEM private key block is refused under any name; a public key is fine; the message has no key text.</summary>
    [Fact]
    public void PemPrivateKeyValue_IsRefusedUnderAnyName()
    {
        const string pem = "-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA\n-----END RSA PRIVATE KEY-----";
        var line = Assert.Single(Evaluate(("Totally:Harmless:Name", pem)));
        Assert.Contains("Totally:Harmless:Name", line);
        Assert.DoesNotContain("MIIEow", line);
        Assert.Single(Evaluate(("Other:Setting", "-----BEGIN PRIVATE KEY-----\nabc\n-----END PRIVATE KEY-----")));
        Assert.Empty(Evaluate(("Other:Setting", "-----BEGIN PUBLIC KEY-----\nabc\n-----END PUBLIC KEY-----")));
        Assert.Empty(Evaluate(("ServiceAuth:PrivateKeyPath", "/run/secrets/key.pem")));
    }

    /// <summary>A numbered array entry is judged by its parent name too (also plural), without flagging innocent arrays.</summary>
    [Theory]
    [InlineData("Keycloak:ClientSecrets:0", true)]
    [InlineData("Billing:ApiKeys:1", true)]
    [InlineData("Auth:Tokens:0", true)]
    [InlineData("Keycloak:RedirectUris:0", false)]
    [InlineData("Cors:Origins:0", false)]
    public void NumberedArrayEntries_CheckTheParentName(string key, bool refused)
    {
        var violations = Evaluate((key, "some-value"));
        Assert.Equal(refused, violations.Count > 0);
        Assert.DoesNotContain("some-value", string.Join(" ", violations));
    }
}

/// <summary>A tiny loopback HTTP server over raw sockets that records what it was sent.</summary>
internal sealed class MiniHttpServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Func<string> _response;
    private readonly List<string> _requests = new();
    private bool _stopped;

    public MiniHttpServer(Func<string> response)
    {
        _response = response;
        _listener.Start();
        _ = Task.Run(Loop);
    }

    /// <summary>Gets the port.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Gets the raw request texts received so far.</summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_requests)
            {
                return _requests.ToList();
            }
        }
    }

    public void Dispose()
    {
        _stopped = true;
        _listener.Stop();
    }

    private async Task Loop()
    {
        while (!_stopped)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                var stream = client.GetStream();
                var buffer = new byte[8192];
                var text = new StringBuilder();
                while (!text.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    var n = await stream.ReadAsync(buffer).ConfigureAwait(false);
                    if (n == 0)
                    {
                        break;
                    }

                    text.Append(Encoding.ASCII.GetString(buffer, 0, n));
                }

                lock (_requests)
                {
                    _requests.Add(text.ToString());
                }

                await stream.WriteAsync(Encoding.ASCII.GetBytes(_response())).ConfigureAwait(false);
            }
            catch (Exception) when (_stopped)
            {
                return;
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>VS-06: redirects are never followed.</summary>
public sealed class NoRedirectTests
{
    /// <summary>A 307 from the vault address is a typed failure and the redirect target never receives a request (so never the token).</summary>
    [Fact]
    public async Task ARedirect_IsNotFollowed_AndTheTokenIsNotForwarded()
    {
        using var target = new MiniHttpServer(() => "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
        using var vault = new MiniHttpServer(() => $"HTTP/1.1 307 Temporary Redirect\r\nLocation: http://127.0.0.1:{target.Port}/v1/secret/data/agentplatform/a/b\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        var config = TestData.Config(
            ("Secrets:Provider", "HashiCorp"), ("Secrets:HashiCorp:Address", $"http://127.0.0.1:{vault.Port}"),
            ("Secrets:HashiCorp:AuthMethod", "Token"), ("Secrets:HashiCorp:Token", "token-that-must-not-travel"));
        var store = SecretStoreFactory.Create(config, new SecretsOptions { Provider = "HashiCorp" }, true, TimeProvider.System, _ => null);

        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => store.GetAsync(new SecretName("a/b"), default));

        Assert.Single(vault.Requests);
        Assert.Contains("X-Vault-Token", vault.Requests[0], StringComparison.OrdinalIgnoreCase);
        Assert.Empty(target.Requests);
    }
}

/// <summary>VS-09: Azure Authority.</summary>
public sealed class AzureAuthorityTests
{
    /// <summary>An http (or relative) authority is refused outside Development; Development accepts only loopback http; the default is fine.</summary>
    [Fact]
    public void Authority_MustBeHttps_OutsideDevelopment()
    {
        var ts = TimeSpan.FromSeconds(1);
        Assert.Throws<SecretConfigurationException>(() => new AzureKeyVaultSecretStore(new HttpClient(), new AzureKeyVaultOptions { VaultName = "v", Authority = "http://login.example.com" }, _ => null, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new AzureKeyVaultSecretStore(new HttpClient(), new AzureKeyVaultOptions { VaultName = "v", Authority = "http://127.0.0.1:9000" }, _ => null, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new AzureKeyVaultSecretStore(new HttpClient(), new AzureKeyVaultOptions { VaultName = "v", Authority = "login" }, _ => null, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new AzureKeyVaultSecretStore(new HttpClient(), new AzureKeyVaultOptions { VaultName = "v", Authority = "http://login.example.com" }, _ => null, TimeProvider.System, ts, isDevelopment: true));

        _ = new AzureKeyVaultSecretStore(new HttpClient(), new AzureKeyVaultOptions { VaultName = "v" }, _ => null, TimeProvider.System, ts);
        _ = new AzureKeyVaultSecretStore(new HttpClient(), new AzureKeyVaultOptions { VaultName = "v", Authority = "http://127.0.0.1:9000" }, _ => null, TimeProvider.System, ts, isDevelopment: true);
    }
}

/// <summary>VS-14: response body cap.</summary>
public sealed class ResponseCapTests
{
    private sealed class Fixed : HttpMessageHandler
    {
        private readonly Func<HttpResponseMessage> _make;

        public Fixed(Func<HttpResponseMessage> make) => _make = make;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(_make());
    }

    /// <summary>A body with no declared length that streams without end.</summary>
    private sealed class EndlessContent : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var chunk = new byte[64 * 1024];
            for (var i = 0; i < 64; i++)
            {
                await stream.WriteAsync(chunk).ConfigureAwait(false);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    private static HashiCorpVaultSecretStore Store(HttpMessageHandler handler) =>
        new(new HttpClient(handler), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" }, true, TimeProvider.System, TimeSpan.FromSeconds(5));

    /// <summary>A declared oversized body and an undeclared endless one both fail with the typed exception; a normal body is unaffected.</summary>
    [Fact]
    public async Task OversizedBodies_FailTyped()
    {
        var huge = new string('x', (int)SecretHttp.MaxResponseBytes + 10);
        var declared = Store(new Fixed(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(huge, Encoding.UTF8, "application/json") }));
        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => declared.GetAsync(new SecretName("a/b"), default));

        var chunked = Store(new Fixed(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new EndlessContent() }));
        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => chunked.GetAsync(new SecretName("a/b"), default));

        var normal = Store(new Fixed(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"data\":{\"data\":{\"value\":\"ok\"},\"metadata\":{\"version\":3}}}", Encoding.UTF8, "application/json"),
        }));
        Assert.Equal("ok", (await normal.GetAsync(new SecretName("a/b"), default)).Reveal());
    }
}

/// <summary>VS-16: SecretName never prints its name by accident.</summary>
public sealed class SecretNameRedactionTests
{
    /// <summary>ToString and string interpolation give the fixed placeholder; Value still holds the name.</summary>
    [Fact]
    public void ToString_IsRedacted()
    {
        var name = new SecretName("service-auth/runner-private-key");
        Assert.Equal("[secret-name]", name.ToString());
        Assert.DoesNotContain("runner", $"{name}");
        Assert.Equal("service-auth/runner-private-key", name.Value);
    }
}
