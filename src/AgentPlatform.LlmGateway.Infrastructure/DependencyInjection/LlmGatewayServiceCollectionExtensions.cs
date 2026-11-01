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
// itself - a consuming host chooses explicitly (AddAnthropicProviderClient/AddOpenAiProviderClient,
// and AddVaultProviderKeySecretStore/AddInMemoryProviderKeySecretStore), since which providers/keys
// a given deployment actually uses is a real per-environment decision, not something this library
// should default silently. There is deliberately no AddFakeProviderClient extension here either:
// FakeLlmProviderClient (Infrastructure/ExternalServices) has no DI registration path at all - a
// test or local-dev caller constructs it directly, by design (per an earlier security review pass,
// confirmed by grep: this keeps the fake structurally impossible to wire into a real deployment by
// a stray configuration flag, rather than merely "not the default").

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;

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

        services.AddDbContext<CostLedgerDbContext>(o => o.UseSqlServer(costLedgerConnectionString));

        services.TryAddSingleton(TimeProvider.System);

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
        services.AddSingleton<ITenantRoutingTableProvider, ConfigurationTenantRoutingTableProvider>();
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
    /// Registers a real, in-memory <see cref="IProviderKeySecretStore"/> seeded with the given
    /// keys - the path every test and local-dev run in this environment actually uses, since no
    /// Vault server is reachable here. Never register this with production key values.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <param name="keysByProviderId">The fixed provider-id-to-key map to serve.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddInMemoryProviderKeySecretStore(this IServiceCollection services, IReadOnlyDictionary<string, string> keysByProviderId)
    {
        services.AddSingleton<IProviderKeySecretStore>(new InMemoryProviderKeySecretStore(keysByProviderId));
        return services;
    }

    /// <summary>
    /// Registers <see cref="VaultHttpProviderKeySecretStore"/> against configuration's Vault
    /// address/path settings. See that class's own file header for its unit-tested-only, not
    /// integration-tested, verification status - no Vault server is reachable in this environment.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <param name="configuration">Configuration root, used to bind <see cref="VaultProviderKeyOptions"/>.</param>
    /// <param name="vaultToken">The Vault token to attach as the X-Vault-Token header - supplied by the caller's own bootstrap process, never read from this method's own configuration argument.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddVaultProviderKeySecretStore(this IServiceCollection services, IConfiguration configuration, string vaultToken)
    {
        var vaultOptions = configuration.GetSection(VaultProviderKeyOptions.SectionName).Get<VaultProviderKeyOptions>() ?? new VaultProviderKeyOptions();

        // SECURITY REVIEW HARDENING (H1): fail fast, at registration time, rather than lazily at
        // first HTTP call - and reject a non-HTTPS Vault address (loopback excepted, for local dev
        // against a Vault dev-mode server on http://127.0.0.1) so an operator misconfiguration never
        // puts the X-Vault-Token header on the wire in cleartext over a real network.
        if (!Uri.TryCreate(vaultOptions.Address, UriKind.Absolute, out var vaultUri))
        {
            throw new InvalidOperationException(
                $"LlmGateway:Vault:Address ('{vaultOptions.Address}') is not a valid absolute URI.");
        }
        var isLoopback = vaultUri.IsLoopback;
        if (vaultUri.Scheme != Uri.UriSchemeHttps && !isLoopback)
        {
            throw new InvalidOperationException(
                $"LlmGateway:Vault:Address ('{vaultOptions.Address}') must use https:// (loopback http:// is allowed only for local dev-mode Vault) - refusing to send X-Vault-Token over a non-loopback, non-TLS connection.");
        }

        services.AddHttpClient<VaultHttpProviderKeySecretStore>(client =>
        {
            client.BaseAddress = vaultUri;
            client.DefaultRequestHeaders.Add("X-Vault-Token", vaultToken);
        });

        services.AddSingleton<IProviderKeySecretStore>(sp =>
        {
            var httpClient = sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient(nameof(VaultHttpProviderKeySecretStore));
            var logger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<VaultHttpProviderKeySecretStore>>();
            return new VaultHttpProviderKeySecretStore(httpClient, vaultOptions.SecretPathPrefix, logger);
        });

        return services;
    }

    /// <summary>
    /// Registers the real Anthropic Messages API adapter, with per-request key fetching via
    /// whichever <see cref="IProviderKeySecretStore"/> is registered. See
    /// <see cref="AnthropicMessagesLlmProviderClient"/>'s own header for its unit-tested-only
    /// verification status.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddAnthropicProviderClient(this IServiceCollection services)
    {
        // NOTE: the key-attaching handler is constructed inline inside AddHttpMessageHandler,
        // never as its own named DI registration - two providers sharing the same concrete
        // ProviderApiKeyDelegatingHandler type registered via AddTransient would collide under
        // GetRequiredService<ProviderApiKeyDelegatingHandler>() (DI resolves the LAST registration
        // for an unqualified type), silently attaching the wrong provider's key. Each call site
        // below captures its own provider id and header-shaping delegate in its own closure instead.
        services.AddHttpClient<AnthropicMessagesLlmProviderClient>(client =>
        {
            client.BaseAddress = new Uri("https://api.anthropic.com");
        }).AddHttpMessageHandler(sp => new ProviderApiKeyDelegatingHandler(
            sp.GetRequiredService<IProviderKeySecretStore>(),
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
    /// Registers the real OpenAI Chat Completions API adapter, with per-request key fetching via
    /// whichever <see cref="IProviderKeySecretStore"/> is registered. See
    /// <see cref="OpenAiChatCompletionsLlmProviderClient"/>'s own header for its unit-tested-only
    /// verification status.
    /// </summary>
    /// <param name="services">The service collection to add to.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddOpenAiProviderClient(this IServiceCollection services)
    {
        // See AddAnthropicProviderClient's comment above for why this handler is constructed
        // inline rather than as its own named DI registration.
        services.AddHttpClient<OpenAiChatCompletionsLlmProviderClient>(client =>
        {
            client.BaseAddress = new Uri("https://api.openai.com");
        }).AddHttpMessageHandler(sp => new ProviderApiKeyDelegatingHandler(
            sp.GetRequiredService<IProviderKeySecretStore>(),
            "openai",
            (request, key) => request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key)));

        services.AddTransient<ILlmProviderClient>(sp => sp.GetRequiredService<OpenAiChatCompletionsLlmProviderClient>());
        return services;
    }
}
