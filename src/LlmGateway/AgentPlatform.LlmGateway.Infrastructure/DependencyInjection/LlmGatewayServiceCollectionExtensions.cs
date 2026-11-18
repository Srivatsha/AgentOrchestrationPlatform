// File: LlmGatewayServiceCollectionExtensions.cs
// The composition-root equivalent for this component, exactly like
// AgentPlatform.Observability.Infrastructure.DependencyInjection.ObservabilityServiceCollectionExtensions
// and AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection.MultiTenancyServiceCollectionExtensions -
// this chunk has no Api/Worker project of its own (see this project's csproj header for why), so
// this extension method stands in as the one place Infrastructure concretes are wired against
// Application interfaces, the same role Program.cs plays for a component that does have a host.
//
// REQUIRED COMPOSITION ORDER: AddLlmGateway assumes AddObservability() (for IRedactionFilter/
// ILlmSpanEmitter) and AddMultiTenancy() (for ITenantQuotaService) have ALREADY been called on the
// same IServiceCollection - this is a documented required companion step, the same pattern
// AgentPlatform.MultiTenancy's own README documents for UseTenantAwareModelCaching(). Provider
// clients and the provider-key secret store are deliberately NOT registered by AddLlmGateway
// itself - a consuming host chooses explicitly (AddAnthropicProviderClient/AddOpenAiProviderClient),
// since which providers a given deployment actually uses is a real per-environment decision, not
// something this library should default silently. Provider API keys are NOT a host choice any more:
// AddLlmGateway always registers the scoped key store (llm.TenantProviderKeys / llm.ProjectProviderKeys),
// storing in Vault when LlmGateway:Vault:Address is configured, else AES-256-GCM encrypted with
// LlmGateway:ProviderKeys:KeyEncryptionKey, else refusing to store a key at all (no plaintext fallback). The fake provider (FakeLlmProviderClient) has
// no AddFakeProviderClient extension here: a caller constructs and registers it itself. That is not a
// structural barrier: the Agent Runner registers it as an ILlmProviderClient in every environment (it is the
// key-free provider the routing chain can fall through to), so a deployment CAN route to it. What protects a
// tenant that must use its own keys is the routing policy: with the tenant's RequireProjectKeys on, a chain
// entry skipped for a missing key is refused (ProviderKeyMissing) rather than falling through to the fake.
// The HttpClients of the Anthropic, OpenAI and Vault clients have their default HTTP loggers removed
// (RemoveAllLoggers), because the default handlers log request headers at Trace and those carry the keys.

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;
using AgentPlatform.LlmGateway.Infrastructure.Security;
using AgentPlatform.Secrets.Application;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>
/// Extension methods composing this component's real implementations behind its Application-level
/// ports. See this file's header for the required call order relative to <c>AddObservability()</c>
/// and <c>AddMultiTenancy()</c>.
/// </summary>
public static class LlmGatewayServiceCollectionExtensions
{
    /// <summary>
    /// Registers the core Gateway pipeline: redaction/telemetry adapters, rate limiting, circuit
    /// breaking, routing, budget enforcement, and <see cref="ILlmGateway"/> itself.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <param name="configuration">Configuration root, used to bind <see cref="LlmGatewayOptions"/> and <see cref="LlmRoutingOptions"/>.</param>
    /// <param name="costLedgerConnectionString">The SQL Server connection string for <see cref="CostLedgerDbContext"/> (observability.CostLedger).</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind LlmGatewayOptions/LlmRoutingOptions from configuration.
    /// 2. Register CostLedgerDbContext against the given connection string.
    /// 3. Register the redaction/telemetry adapters over whatever IRedactionFilter/ILlmSpanEmitter
    ///    AddObservability already registered - these resolve to a missing-service exception at
    ///    first use if that call order was skipped, which is the intended fail-fast signal.
    /// 4. Register rate limiting, circuit breaking, routing, the provider registry, the budget
    ///    guard (over whatever ITenantQuotaService AddMultiTenancy already registered), and
    ///    ILlmGateway itself.
    /// </remarks>
    public static IServiceCollection AddLlmGateway(this IServiceCollection services, IConfiguration configuration, string costLedgerConnectionString)
    {
        services.Configure<LlmGatewayOptions>(configuration.GetSection(LlmGatewayOptions.SectionName));
        services.Configure<LlmRoutingOptions>(configuration.GetSection(LlmRoutingOptions.SectionName));
        services.Configure<ProviderKeyOptions>(configuration.GetSection(ProviderKeyOptions.SectionName));

        services.AddDbContext<CostLedgerDbContext>(o => o.UseSqlServer(costLedgerConnectionString));
        services.AddDbContextFactory<LlmSettingsDbContext>(o => o.UseSqlServer(costLedgerConnectionString));

        services.TryAddSingleton(TimeProvider.System);

        AddProviderKeyStorage(services, configuration);

        // Added 2026-10-31: the real, default IPromptComplexityClassifier - see that interface's
        // own header for why this exists (a caller whose complexity isn't already fixed by its own
        // node/call-site type, unlike every other real caller in this codebase). TryAdd, not Add,
        // so a consuming host can still register its own implementation (e.g. a smarter classifier
        // later) ahead of this call and have it win - the same swappable-default pattern
        // TryAddSingleton(TimeProvider.System) just above already establishes in this method.
        services.TryAddSingleton<IPromptComplexityClassifier, HeuristicPromptComplexityClassifier>();

        services.AddScoped<IPromptRedactor, ObservabilityPromptRedactorAdapter>();
        services.AddScoped<ILlmCallTelemetryPublisher, ObservabilityLlmCallTelemetryPublisherAdapter>();
        services.AddScoped<ITenantTokenBudgetGuard, EfTenantTokenBudgetGuard>();

        services.AddSingleton<IRateLimiter, TokenBucketRateLimiter>();
        services.AddSingleton<ICircuitBreakerGate, PollyCircuitBreakerGate>();
        // Routing: the tenant's table lives in llm.Routes (cached at most 30 s, cleared on an admin change); a tenant
        // with no rows falls back to the appsettings LlmRouting:* provider unchanged.
        services.AddSingleton<ConfigurationTenantRoutingTableProvider>();
        services.AddSingleton(sp => new DatabaseTenantRoutingTableProvider(
            sp.GetRequiredService<IDbContextFactory<LlmSettingsDbContext>>(),
            sp.GetRequiredService<ConfigurationTenantRoutingTableProvider>(),
            sp.GetRequiredService<TimeProvider>(),
            TimeSpan.FromSeconds(RoutingCacheSeconds)));
        services.AddSingleton<ITenantRoutingTableProvider>(sp => sp.GetRequiredService<DatabaseTenantRoutingTableProvider>());
        services.AddSingleton<IRoutingTableCache>(sp => sp.GetRequiredService<DatabaseTenantRoutingTableProvider>());
        services.AddSingleton<SqlRoutingRouteStore>();
        services.AddSingleton<IRoutingRouteStore>(sp => sp.GetRequiredService<SqlRoutingRouteStore>());
        services.AddSingleton<ITenantLlmSettingsStore, SqlTenantLlmSettingsStore>();

        // Keys: store (admin write side), secret reader (call path only), resolver, cache, admin services.
        services.AddSingleton<IProviderKeyCache>(sp => new ProviderKeyCache(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ProviderKeyOptions>>().Value.CacheLifetime));
        services.AddSingleton<SqlProviderKeyStore>();
        services.AddSingleton<IProviderKeyStore>(sp => sp.GetRequiredService<SqlProviderKeyStore>());
        services.AddSingleton<IProviderKeySecretReader>(sp => sp.GetRequiredService<SqlProviderKeyStore>());
        // Rotation and per-key-id counts (operator command-line switch only) and the background startup check that logs
        // rows under key-encryption key ids this host does not hold.
        services.AddSingleton<IProviderKeyRotationService, SqlProviderKeyRotationService>();
        services.AddHostedService<ProviderKeyKekStartupCheck>();
        services.AddScoped<IProviderKeyResolver, ProviderKeyResolver>();
        services.AddScoped<IProviderKeyAdminService, ProviderKeyAdminService>();
        services.AddScoped<ITenantLlmSettingsService, TenantLlmSettingsService>();
        services.AddScoped<IRoutingAdminService, RoutingAdminService>();
        services.AddScoped<IUsageQueryService, SqlUsageQueryService>();
        services.AddScoped<ILlmProviderRegistry, InMemoryLlmProviderRegistry>();
        services.AddScoped<IModelRoutingPolicy, DefaultModelRoutingPolicy>();

        services.AddScoped<ILlmGateway>(sp =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LlmGatewayOptions>>().Value;
            return new LlmGatewayService(
                sp.GetRequiredService<IPromptRedactor>(),
                sp.GetRequiredService<IModelRoutingPolicy>(),
                sp.GetRequiredService<IRateLimiter>(),
                sp.GetRequiredService<ICircuitBreakerGate>(),
                sp.GetRequiredService<ITenantTokenBudgetGuard>(),
                sp.GetRequiredService<ILlmCallTelemetryPublisher>(),
                options.MaxRateLimitWait,
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LlmGatewayService>>());
        });

        return services;
    }

    /// <summary>
    /// Registers the real Anthropic Messages API adapter. The API key is attached per request from the credential
    /// the Gateway resolved for that call (see <see cref="ProviderApiKeyDelegatingHandler"/>); nothing is fetched
    /// at startup. See <see cref="AnthropicMessagesLlmProviderClient"/>'s own header for its unit-tested-only
    /// verification status.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <param name="baseAddress">Optional base address replacing https://api.anthropic.com (for a proxy, or the in-process stub in tests); must be https, or http on a loopback address. Set by code at composition, never from a request.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddAnthropicProviderClient(this IServiceCollection services, Uri? baseAddress = null)
    {
        var address = ValidatedProviderAddress(baseAddress, "https://api.anthropic.com");
        // NOTE: the key-attaching handler is constructed inline inside AddHttpMessageHandler, never as its own
        // named DI registration - each call site captures its own provider id and header-shaping delegate in
        // its own closure, so two providers can never be wired to each other's header shape.
        services.AddHttpClient<AnthropicMessagesLlmProviderClient>(client =>
        {
            client.BaseAddress = address;
        }).RemoveAllLoggers().AddHttpMessageHandler(_ => new ProviderApiKeyDelegatingHandler(
            "anthropic",
            (request, key) =>
            {
                request.Headers.Add("x-api-key", key);
                request.Headers.Add("anthropic-version", "2023-06-01");
            }));

        services.AddTransient<ILlmProviderClient>(sp => sp.GetRequiredService<AnthropicMessagesLlmProviderClient>());
        return services;
    }

    /// <summary>
    /// Registers the real OpenAI Chat Completions API adapter. The API key is attached per request from the
    /// credential the Gateway resolved for that call; nothing is fetched at startup. See
    /// <see cref="OpenAiChatCompletionsLlmProviderClient"/>'s own header for its unit-tested-only verification status.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <param name="baseAddress">Optional base address replacing https://api.openai.com; same rules as for the Anthropic client.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddOpenAiProviderClient(this IServiceCollection services, Uri? baseAddress = null)
    {
        var address = ValidatedProviderAddress(baseAddress, "https://api.openai.com");
        // See AddAnthropicProviderClient's comment above for why this handler is constructed inline.
        services.AddHttpClient<OpenAiChatCompletionsLlmProviderClient>(client =>
        {
            client.BaseAddress = address;
        }).RemoveAllLoggers().AddHttpMessageHandler(_ => new ProviderApiKeyDelegatingHandler(
            "openai",
            (request, key) => request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key)));

        services.AddTransient<ILlmProviderClient>(sp => sp.GetRequiredService<OpenAiChatCompletionsLlmProviderClient>());
        return services;
    }

    /// <summary>Returns the provider base address to use, refusing anything that is not https (loopback http allowed) so a provider key is never sent in cleartext over a network.</summary>
    /// <param name="requested">The caller's override, or null for the provider's public address.</param>
    /// <param name="defaultAddress">The provider's public https address.</param>
    /// <returns>The validated absolute address.</returns>
    /// <exception cref="InvalidOperationException">When the override is relative, carries credentials in the URL, or is plain http to a non-loopback host.</exception>
    private static Uri ValidatedProviderAddress(Uri? requested, string defaultAddress)
    {
        var address = requested ?? new Uri(defaultAddress);
        if (!address.IsAbsoluteUri || !string.IsNullOrEmpty(address.UserInfo)
            || (address.Scheme != Uri.UriSchemeHttps && !(address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
        {
            throw new InvalidOperationException("A provider base address must be an absolute https URL (plain http only for a loopback host) with no embedded credentials.");
        }

        return address;
    }

    /// <summary>
    /// Registers the secure storage behind provider keys: the AES-256-GCM cipher when a key-encryption key is
    /// configured, and the Vault client when a Vault address is configured. Both optional; with neither,
    /// setting a key is refused at runtime (never a plaintext fallback).
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Supplies LlmGateway:ProviderKeys and LlmGateway:Vault.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read ProviderKeyOptions; when key-encryption keys are present (the single shorthand or the KeyEncryptionKeys ring),
    ///    decode and validate them NOW (fail fast at startup, with messages that never print a value) and register the cipher.
    /// 2. Read the Vault options; when an address is set, require https (loopback http allowed for dev), require a
    ///    token, and register the Vault client.
    /// </remarks>
    private static void AddProviderKeyStorage(IServiceCollection services, IConfiguration configuration)
    {
        var keyOptions = configuration.GetSection(ProviderKeyOptions.SectionName).Get<ProviderKeyOptions>() ?? new ProviderKeyOptions();
        if (services.GetSecretsSeamState() is { Active: true })
        {
            // build-vault-secrets: the key-encryption key ring comes from the secrets provider (llm/provider-kek-ring) and is swapped in
            // place on rotation. The legacy LlmGateway:ProviderKeys settings are ignored here (and refused by the production guard).
            ProviderKeyRingSeam.Register(services);
        }
        else
        {
            var ring = keyOptions.BuildKeyRing();
            if (ring is not null)
            {
                services.AddSingleton(new AesGcmProviderKeyCipher(ring.Keys, ring.ActiveId));
            }
        }

        var vaultOptions = configuration.GetSection(VaultProviderKeyOptions.SectionName).Get<VaultProviderKeyOptions>() ?? new VaultProviderKeyOptions();
        if (!vaultOptions.IsConfigured)
        {
            return;
        }

        // Fail fast at registration, and reject a non-HTTPS Vault address (loopback excepted, for local dev
        // against a Vault dev-mode server) so an operator misconfiguration never puts the X-Vault-Token header
        // on the wire in cleartext over a real network.
        if (!Uri.TryCreate(vaultOptions.Address, UriKind.Absolute, out var vaultUri))
        {
            throw new InvalidOperationException("LlmGateway:Vault:Address is not a valid absolute URI.");
        }

        if (vaultUri.Scheme != Uri.UriSchemeHttps && !vaultUri.IsLoopback)
        {
            throw new InvalidOperationException(
                "LlmGateway:Vault:Address must use https:// (loopback http:// is allowed only for local dev-mode Vault) - refusing to send X-Vault-Token over a non-loopback, non-TLS connection.");
        }

        var tokenFromFile = !string.IsNullOrWhiteSpace(vaultOptions.TokenPath);
        if (!tokenFromFile && string.IsNullOrWhiteSpace(vaultOptions.Token))
        {
            throw new InvalidOperationException("LlmGateway:Vault:Token (user secrets, Development only) or LlmGateway:Vault:TokenPath (a mounted token file, for example a Vault Agent sink) is required when LlmGateway:Vault:Address is set.");
        }

        // Fail at startup, not at the first delete, when the prefix is not a KV v2 data path.
        VaultHttpProviderKeyVault.ValidatePathPrefix(vaultOptions.SecretPathPrefix);
        foreach (var previous in vaultOptions.PreviousSecretPathPrefixes)
        {
            VaultHttpProviderKeyVault.ValidatePathPrefix(previous);
        }

        var vaultToken = vaultOptions.Token;
        var vaultClient = services.AddHttpClient<VaultHttpProviderKeyVault>(client =>
        {
            client.BaseAddress = vaultUri;
            if (!tokenFromFile)
            {
                client.DefaultRequestHeaders.Add("X-Vault-Token", vaultToken);
            }
        });
        if (tokenFromFile)
        {
            var tokenPath = vaultOptions.TokenPath;
            vaultClient.AddHttpMessageHandler(() => new VaultTokenFileHandler(tokenPath));
        }

        vaultClient.RemoveAllLoggers();
        services.AddSingleton<IProviderKeyVault>(sp =>
            new VaultHttpProviderKeyVault(
                sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient(nameof(VaultHttpProviderKeyVault)),
                vaultOptions.SecretPathPrefix,
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<VaultHttpProviderKeyVault>>(),
                vaultOptions.PreviousSecretPathPrefixes));
    }

    /// <summary>The routing-table cache lifetime in seconds (at most 30, per the design).</summary>
    private const int RoutingCacheSeconds = 30;
}
