// File: GuardAndRegistrationTests.cs
// Tests of the production start refusal (each rule of ProductionSecretGuard), of AddPlatformSecrets (Development default, production
// refusal, adapter selection), of the host warm-up service, of the vault configuration overlay and of the adapters' own configuration
// refusals (a static token or API key outside Development, an insecure address, a Development store outside Development).

using AgentPlatform.Secrets.Adapters.AzureKeyVault;
using AgentPlatform.Secrets.Adapters.CyberArkConjur;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.Secrets.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentPlatform.Secrets.Tests;

/// <summary>Tests of rules (a), (b) and (c) of the production guard.</summary>
public sealed class ProductionSecretGuardTests
{
    private static IReadOnlyList<string> Evaluate(bool development, params (string, string?)[] pairs) =>
        ProductionSecretGuard.Evaluate(TestData.Config(pairs), development);

    /// <summary>Development checks nothing, so user secrets and legacy settings keep working.</summary>
    [Fact]
    public void Development_AllowsEverything()
    {
        Assert.Empty(Evaluate(true, ("Artifacts:S3:SecretAccessKey", "k"), ("ConnectionStrings:Gateway", "Server=x;Password=p")));
    }

    /// <summary>Rule (a): outside Development the provider must be set and must not be Development.</summary>
    [Fact]
    public void RuleA_ProviderMustBeSet_AndNotDevelopment()
    {
        Assert.Contains(Evaluate(false), v => v.Contains("Secrets:Provider is not set"));
        Assert.Contains(Evaluate(false, ("Secrets:Provider", "Development")), v => v.Contains("Secrets:Provider=Development"));
        Assert.Empty(Evaluate(false, ("Secrets:Provider", "HashiCorp")));
        Assert.Empty(Evaluate(false, ("Secrets:Provider", "AzureKeyVault")));
        Assert.Empty(Evaluate(false, ("Secrets:Provider", "CyberArkConjur")));
    }

    /// <summary>Rule (b): every registered secret-bearing key is refused when non-empty, from any source, and the message names the key only.</summary>
    [Theory]
    [InlineData("Artifacts:Encryption:KeyEncryptionKeys:kek1")]
    [InlineData("Artifacts:S3:AccessKeyId")]
    [InlineData("Artifacts:S3:SecretAccessKey")]
    [InlineData("LlmGateway:ProviderKeys:KeyEncryptionKey")]
    [InlineData("LlmGateway:ProviderKeys:KeyEncryptionKeys:0:Key")]
    [InlineData("LlmGateway:Vault:Token")]
    [InlineData("ServiceAuth:PrivateKeyPem")]
    [InlineData("Jwt:SigningKeyBase64")]
    [InlineData("Observability:Otlp:Headers")]
    [InlineData("Secrets:HashiCorp:Token")]
    [InlineData("Secrets:CyberArkConjur:ApiKey")]
    [InlineData("Secrets:Development:artifacts/kek-ring")]
    public void RuleB_SecretBearingKeys_AreRefused(string key)
    {
        const string value = "do-not-print-this-VALUE-123";
        var violations = Evaluate(false, ("Secrets:Provider", "HashiCorp"), (key, value));
        var violation = Assert.Single(violations);
        Assert.Contains(key, violation);
        Assert.DoesNotContain(value, violation);

        Assert.Empty(Evaluate(false, ("Secrets:Provider", "HashiCorp"), (key, string.Empty)));
        Assert.Empty(Evaluate(false, ("Secrets:Provider", "HashiCorp"), (key, null)));
    }

    /// <summary>A connection string with a password is refused; an integrated one and a non-secret key list entry are fine.</summary>
    [Fact]
    public void RuleB_ConnectionStringWithAPassword_IsRefused()
    {
        var pw = Evaluate(false, ("Secrets:Provider", "HashiCorp"), ("ConnectionStrings:Gateway", "Server=db;Database=x;User Id=app;Password=hunter2;"));
        Assert.Contains(pw, v => v.Contains("ConnectionStrings:Gateway") && !v.Contains("hunter2"));
        var pwd = Evaluate(false, ("Secrets:Provider", "HashiCorp"), ("ConnectionStrings:Tenancy", "Server=db;Pwd=hunter2"));
        Assert.Contains(pwd, v => v.Contains("ConnectionStrings:Tenancy"));
        Assert.Empty(Evaluate(false, ("Secrets:Provider", "HashiCorp"), ("ConnectionStrings:Gateway", "Server=db;Database=x;Trusted_Connection=True;")));
        Assert.Empty(Evaluate(false, ("Secrets:Provider", "HashiCorp"), ("ConnectionStrings:Gateway", "Server=db;Password=;")));
    }

    /// <summary>Rule (c): a secret-shaped leaf name outside the allowlist is refused; path settings and non-secret names are fine.</summary>
    [Theory]
    [InlineData("Keycloak:ClientSecret", true)]
    [InlineData("Smtp:Password", true)]
    [InlineData("Smtp:Pwd", true)]
    [InlineData("Some:PrivateKey", true)]
    [InlineData("Some:Section:Token", true)]
    [InlineData("Billing:ApiKey", true)]
    [InlineData("Billing:Items:0:ApiKey", true)]
    [InlineData("ServiceAuth:PrivateKeyPath", false)]
    [InlineData("Secrets:HashiCorp:SecretIdPath", false)]
    [InlineData("Secrets:HashiCorp:JwtPath", false)]
    [InlineData("LlmGateway:Vault:TokenPath", false)]
    [InlineData("LlmGateway:ProviderKeys:ActiveKeyEncryptionKeyId", false)]
    [InlineData("ServiceAuth:PublicKeyPem", false)]
    [InlineData("Logging:LogLevel:Default", false)]
    [InlineData("GITHUB_TOKEN", false)]
    public void RuleC_Heuristic(string key, bool refused)
    {
        var violations = Evaluate(false, ("Secrets:Provider", "HashiCorp"), (key, "some-value"));
        Assert.Equal(refused, violations.Count > 0);
        if (refused)
        {
            Assert.DoesNotContain("some-value", string.Join(" ", violations));
        }
    }

    /// <summary>The check covers every configuration source: a value in the second source is found even when the first source holds an empty one.</summary>
    [Fact]
    public void AnySource_IsChecked()
    {
        var root = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:Provider"] = "HashiCorp", ["Artifacts:S3:SecretAccessKey"] = string.Empty })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Artifacts:S3:SecretAccessKey"] = "from-env" })
            .Build();
        Assert.Contains(ProductionSecretGuard.Evaluate(root, false), v => v.Contains("Artifacts:S3:SecretAccessKey"));
    }

    /// <summary>Enforce throws a configuration exception listing every violated key, never a value.</summary>
    [Fact]
    public void Enforce_ThrowsWithEveryKey()
    {
        var config = TestData.Config(("Artifacts:S3:SecretAccessKey", "aaa-secret"), ("Jwt:SigningKeyBase64", "bbb-secret"));
        var ex = Assert.Throws<SecretConfigurationException>(() => ProductionSecretGuard.Enforce(config, false));
        Assert.Contains("Refusing to start", ex.Message);
        Assert.Contains("Secrets:Provider", ex.Message);
        Assert.Contains("Artifacts:S3:SecretAccessKey", ex.Message);
        Assert.Contains("Jwt:SigningKeyBase64", ex.Message);
        Assert.DoesNotContain("aaa-secret", ex.Message);
        Assert.DoesNotContain("bbb-secret", ex.Message);
    }
}

/// <summary>Tests of AddPlatformSecrets, the warm-up, the overlay and the adapter configuration refusals.</summary>
public sealed class RegistrationTests
{
    private static IConfigurationRoot Dev(params (string, string?)[] pairs) => TestData.Config(pairs);

    /// <summary>In Development with no provider the seam is inactive: no provider is registered and legacy settings apply.</summary>
    [Fact]
    public void Development_WithNoProvider_IsInactive()
    {
        var services = new ServiceCollection();
        services.AddPlatformSecrets(Dev(), new FakeEnvironment("Development"));
        var state = Assert.IsType<SecretsSeamState>(services.GetSecretsSeamState());
        Assert.False(state.Active);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPlatformSecretProvider));
    }

    /// <summary>Outside Development with no provider the host refuses to start; with secrets in configuration it refuses too.</summary>
    [Fact]
    public void Production_RefusesToStart_WithoutAProvider_OrWithSecretsInConfig()
    {
        Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddPlatformSecrets(Dev(), new FakeEnvironment("Production")));
        Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddPlatformSecrets(
            Dev(("Secrets:Provider", "Development")), new FakeEnvironment("Production")));
        var ex = Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddPlatformSecrets(
            Dev(("Secrets:Provider", "HashiCorp"), ("Artifacts:Encryption:KeyEncryptionKeys:k1", TestData.NewKey())), new FakeEnvironment("Staging")));
        Assert.Contains("Artifacts:Encryption:KeyEncryptionKeys:k1", ex.Message);
    }

    /// <summary>The provider setting selects the adapter; an unknown name is refused when the store is first built.</summary>
    [Fact]
    public void ProviderSetting_SelectsTheAdapter()
    {
        var fake = new FakeHashiCorp();
        var hashi = BuildProvider(("Secrets:Provider", "HashiCorp"), ("Secrets:HashiCorp:Address", "http://127.0.0.1:8200"), ("Secrets:HashiCorp:AuthMethod", "Token"), ("Secrets:HashiCorp:Token", "static-token"));
        Assert.IsType<HashiCorpVaultSecretStore>(hashi.GetRequiredService<ISecretStore>());
        Assert.IsType<DevelopmentSecretStore>(BuildProvider(("Secrets:Provider", "Development")).GetRequiredService<ISecretStore>());
        Assert.IsType<AzureKeyVaultSecretStore>(BuildProvider(("Secrets:Provider", "AzureKeyVault"), ("Secrets:AzureKeyVault:VaultName", "v1")).GetRequiredService<ISecretStore>());
        Assert.IsType<ConjurSecretStore>(BuildProvider(
            ("Secrets:Provider", "CyberArkConjur"), ("Secrets:CyberArkConjur:ApplianceUrl", "https://conjur.test"), ("Secrets:CyberArkConjur:ServiceId", "k8s"),
            ("Secrets:CyberArkConjur:HostId", "host/x")).GetRequiredService<ISecretStore>());
        Assert.Throws<SecretConfigurationException>(() => BuildProvider(("Secrets:Provider", "Nonsense")).GetRequiredService<ISecretStore>());
        Assert.NotNull(fake);
    }

    private static ServiceProvider BuildProvider(params (string, string?)[] pairs)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPlatformSecrets(Dev(pairs), new FakeEnvironment("Development"));
        return services.BuildServiceProvider();
    }

    /// <summary>The warm-up service reads every required secret at start and stops the host when one is missing.</summary>
    [Fact]
    public async Task WarmUp_FailsFast_WhenARequiredSecretIsMissing()
    {
        var present = TestData.RingJson("k1", "k1");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPlatformSecrets(Dev(("Secrets:Provider", "Development"), ("Secrets:Development:artifacts/kek-ring", present)), new FakeEnvironment("Development"));
        services.RequireSecret(SecretNames.ArtifactKekRing);
        await using (var ok = services.BuildServiceProvider())
        {
            var hosted = ok.GetServices<IHostedService>().OfType<SecretsHostedService>().Single();
            await hosted.StartAsync(default);
            await hosted.StopAsync(default);
            Assert.Equal("k1", (await ok.GetRequiredService<IPlatformSecretProvider>().GetKeyRingAsync(SecretNames.ArtifactKekRing)).ActiveId);
        }

        services.RequireSecret(SecretNames.LlmProviderKekRing); // not stored anywhere
        await using var broken = services.BuildServiceProvider();
        var failing = broken.GetServices<IHostedService>().OfType<SecretsHostedService>().Single();
        await Assert.ThrowsAsync<SecretNotFoundException>(() => failing.StartAsync(default));
    }

    /// <summary>The overlay puts vault-held settings into configuration, and the production guard does not flag them as config-sourced.</summary>
    [Fact]
    public async Task Overlay_ReadsTheVault_AndTheGuardSkipsIt()
    {
        var fake = new FakeHashiCorp();
        fake.Put("db/platform-connection", "Server=db;Database=x;User Id=app;Password=from-the-vault;");
        fake.Put("auth/user-token-signing-key", TestData.NewKey());
        var secretId = Path.Combine(Path.GetTempPath(), "secret-id-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(secretId, "approle-secret-id");

        var builder = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Secrets:Provider"] = "HashiCorp",
            ["Secrets:HashiCorp:Address"] = "https://vault.test",
            ["Secrets:HashiCorp:AuthMethod"] = "AppRole",
            ["Secrets:HashiCorp:RoleId"] = "role-1",
            ["Secrets:HashiCorp:SecretIdPath"] = secretId,
        });
        var current = builder.Build();
        VaultConfigOverlay.Overlay(builder, current, new FakeEnvironment("Production"), new Dictionary<string, SecretName>
        {
            ["ConnectionStrings:Gateway"] = SecretNames.DatabaseConnection("platform"),
            ["Jwt:SigningKeyBase64"] = SecretNames.UserTokenSigningKey,
            ["ServiceAuth:PublicKeyPem"] = SecretNames.RunnerPublicKey, // not in the vault: left unset
        }, handler: fake);
        var final = builder.Build();

        Assert.Contains("from-the-vault", final["ConnectionStrings:Gateway"]);
        Assert.False(string.IsNullOrEmpty(final["Jwt:SigningKeyBase64"]));
        Assert.Null(final["ServiceAuth:PublicKeyPem"]);
        Assert.Equal(1, fake.Logins);

        // The guard sees the overlay values as vault-sourced: production start still passes.
        Assert.Empty(ProductionSecretGuard.Evaluate(final, false));
        new ServiceCollection().AddPlatformSecrets(final, new FakeEnvironment("Production"), handler: fake);

        // The same value arriving from a normal source is refused.
        var poisoned = new ConfigurationBuilder().AddConfiguration(current).AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Gateway"] = "Server=db;Password=p" }).Build();
        Assert.NotEmpty(ProductionSecretGuard.Evaluate(poisoned, false));
    }

    /// <summary>The overlay does nothing in Development with no provider, and refuses a production configuration holding a secret before any vault call.</summary>
    [Fact]
    public void Overlay_IsInactiveInDevelopment_AndGuardedInProduction()
    {
        var builder = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Gateway"] = "Server=db;Password=p" });
        VaultConfigOverlay.Overlay(builder, builder.Build(), new FakeEnvironment("Development"), new Dictionary<string, SecretName>());

        var fake = new FakeHashiCorp();
        var bad = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Artifacts:S3:SecretAccessKey"] = "x" });
        Assert.Throws<SecretConfigurationException>(() => VaultConfigOverlay.Overlay(bad, bad.Build(), new FakeEnvironment("Production"), new Dictionary<string, SecretName>(), handler: fake));
        Assert.Empty(fake.Requests);
    }

    /// <summary>The Broker secret store is registered only when a provider is configured (Development default is the in-memory backend).</summary>
    [Fact]
    public void BrokerSecretStore_IsRegisteredOnlyWhenConfigured()
    {
        var none = new ServiceCollection().AddBrokerSecretStore(Dev(), new FakeEnvironment("Development"));
        Assert.DoesNotContain(none, d => d.ServiceType == typeof(ISecretStore));
        var some = new ServiceCollection().AddBrokerSecretStore(Dev(("Secrets:Provider", "Development")), new FakeEnvironment("Development"));
        Assert.Contains(some, d => d.ServiceType == typeof(ISecretStore));
        Assert.Throws<SecretConfigurationException>(() => new ServiceCollection().AddBrokerSecretStore(Dev(), new FakeEnvironment("Production")));
    }

    /// <summary>The Broker adapter sections override the platform ones, giving the Broker its own path prefix.</summary>
    [Fact]
    public async Task BrokerStore_UsesItsOwnPathPrefix()
    {
        var fake = new FakeHashiCorp();
        var config = Dev(
            ("Secrets:Provider", "HashiCorp"), ("Secrets:HashiCorp:Address", "http://127.0.0.1:8200"), ("Secrets:HashiCorp:AuthMethod", "Token"),
            ("Secrets:HashiCorp:Token", "static-token"), ("Secrets:Broker:HashiCorp:PathPrefix", "broker-credentials"));
        var options = new SecretsOptions { Provider = "HashiCorp" };
        var platform = SecretStoreFactory.Create(config, options, true, TimeProvider.System, _ => null, broker: false, handler: fake);
        var broker = SecretStoreFactory.Create(config, options, true, TimeProvider.System, _ => null, broker: true, handler: fake);
        await Assert.ThrowsAsync<SecretNotFoundException>(() => platform.GetAsync(new SecretName("x/y"), default));
        await Assert.ThrowsAsync<SecretNotFoundException>(() => broker.GetAsync(new SecretName("x/y"), default));
        Assert.Contains(fake.Requests, r => r.Contains("/v1/secret/data/agentplatform/x/y"));
        Assert.Contains(fake.Requests, r => r.Contains("/v1/secret/data/broker-credentials/x/y"));
    }

    /// <summary>Each adapter refuses what must not run outside Development, an insecure address and an unsafe path.</summary>
    [Fact]
    public void Adapters_RefuseUnsafeConfiguration()
    {
        var http = new HttpClient();
        var ts = TimeSpan.FromSeconds(1);
        Assert.Throws<SecretConfigurationException>(() => new DevelopmentSecretStore(Dev(), false, TimeProvider.System));
        Assert.Throws<SecretConfigurationException>(() => new HashiCorpVaultSecretStore(http, new HashiCorpVaultOptions { Address = "https://v", AuthMethod = "Token", Token = "t" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new HashiCorpVaultSecretStore(http, new HashiCorpVaultOptions { Address = "http://vault.example.com", AuthMethod = "Kubernetes", Role = "r" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new HashiCorpVaultSecretStore(http, new HashiCorpVaultOptions { Address = "https://user:pw@vault", AuthMethod = "Kubernetes", Role = "r" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new HashiCorpVaultSecretStore(http, new HashiCorpVaultOptions { Address = "https://v", AuthMethod = "Kubernetes" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new HashiCorpVaultSecretStore(http, new HashiCorpVaultOptions { Address = "https://v", AuthMethod = "AppRole", RoleId = "r" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new HashiCorpVaultSecretStore(http, new HashiCorpVaultOptions { Address = "https://v", AuthMethod = "Kubernetes", Role = "r", PathPrefix = "../x" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new HashiCorpVaultSecretStore(http, new HashiCorpVaultOptions { Address = "https://v", AuthMethod = "Bogus" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new ConjurSecretStore(http, new ConjurOptions { ApplianceUrl = "https://c", Authenticator = "ApiKey", ApiKey = "k", HostId = "host/x" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new ConjurSecretStore(http, new ConjurOptions { ApplianceUrl = "http://conjur.example.com", ServiceId = "s", HostId = "host/x" }, false, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new AzureKeyVaultSecretStore(http, new AzureKeyVaultOptions { VaultUri = "http://v.vault.azure.net" }, _ => null, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new AzureKeyVaultSecretStore(http, new AzureKeyVaultOptions(), _ => null, TimeProvider.System, ts));
        Assert.Throws<SecretConfigurationException>(() => new AzureKeyVaultSecretStore(http, new AzureKeyVaultOptions { VaultName = "a/b" }, _ => null, TimeProvider.System, ts));

        // Positive controls: the same constructors accept the safe form.
        _ = new HashiCorpVaultSecretStore(new HttpClient(), new HashiCorpVaultOptions { Address = "https://v", AuthMethod = "Token", Token = "t" }, true, TimeProvider.System, ts);
        _ = new ConjurSecretStore(new HttpClient(), new ConjurOptions { ApplianceUrl = "https://c", Authenticator = "ApiKey", ApiKey = "k", HostId = "host/x" }, true, TimeProvider.System, ts);
    }
}
