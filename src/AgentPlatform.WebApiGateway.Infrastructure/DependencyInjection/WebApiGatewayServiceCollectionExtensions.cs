// File: WebApiGatewayServiceCollectionExtensions.cs
// The single composition-root entry point the Api host calls, mirroring the pattern every other
// Tier 2 component's own *ServiceCollectionExtensions establishes (WorkflowRegistryServiceCollectionExtensions,
// MultiTenancyServiceCollectionExtensions). Wires this component's own EF Core context, the
// Durable Task Framework client, the real Workflow Registry and Multi-Tenancy dependencies, and
// every port this component defines to its concrete implementation - Program.cs stays a short,
// declarative list of calls.

using Polly;
using AgentPlatform.AgentCatalog.Infrastructure.DependencyInjection;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Infrastructure.DependencyInjection;
using AgentPlatform.IdentityAccess.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using AgentPlatform.ProjectsService.Infrastructure.DependencyInjection;
using AgentPlatform.QueuesService.Infrastructure.DependencyInjection;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using AgentPlatform.WebApiGateway.Infrastructure.HealthChecks;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;
using DurableTask.Core;
using DurableTask.Core.Serializing;
using DurableTask.SqlServer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;

namespace AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;

/// <summary>Registers this component's services against an <see cref="IServiceCollection"/>.</summary>
public static class WebApiGatewayServiceCollectionExtensions
{
    /// <summary>
    /// Registers every port this component defines against its concrete implementation, the real
    /// Multi-Tenancy and Workflow Registry dependencies, and this component's own EF Core context
    /// and Durable Task Framework client.
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="configuration">
    /// Used to resolve the shared SQL Server connection string, the <c>DurableTask</c> section,
    /// and <c>Gateway:Environment</c> (which of <c>ref.EnvironmentCodes</c>' three values this API
    /// instance serves - see EnvironmentName.cs for why this is configured once at startup, never
    /// accepted per-request).
    /// </param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register the real Multi-Tenancy library (AddMultiTenancy) - this is the ONE registration
    ///    of ITenantContextAccessor for the whole DI container; AddWorkflowRegistry below resolves
    ///    the same instance, which is what lets this Gateway's and the Registry's tenant isolation
    ///    stay consistent within one process.
    /// 2. Register the real, already-Approved Workflow Registry (AddWorkflowRegistry) - this
    ///    component references its real IWorkflowVersionReader directly, per this chunk's own
    ///    dispatch brief, never reimplementing promotion logic.
    /// 3. Register this component's own WebApiGatewayDbContext against the same connection string,
    ///    with the same UseTenantAwareModelCaching companion call every tenant-isolated DbContext
    ///    in this solution requires.
    /// 4. Register the Durable Task Framework client side (SqlOrchestrationService exposed as both
    ///    IOrchestrationService - so DurableTaskSchemaEnsureHostedService can provision the task
    ///    hub - and IOrchestrationServiceClient, backing a TaskHubClient) under this component's
    ///    OWN task hub name/options (DurableTaskDispatchOptions), distinct from Tier 0's.
    /// 5. Register this component's own ports: IWorkflowRunRepository, IIdempotencyStore,
    ///    IChatSessionStore, IPromotedWorkflowVersionResolver, IRunQuotaGuard,
    ///    IWorkflowRunDispatcher, IWorkflowRunReader, IWorkflowRunService, and the EnvironmentName
    ///    singleton WorkflowRunService resolves the served environment from.
    /// 6. Register the run-operations ports (AddRunOperations): the real Approvals client and inbox,
    ///    cancel and run-again, and the run list store.
    /// 7. Register the two real-dependency health checks (DatabaseHealthCheck,
    ///    RegistryReachabilityHealthCheck) here, not in Program.cs, so the latter can reuse the
    ///    already-validated connectionString directly instead of re-deriving it.
    /// 8. Register the Agent Toolkit's real AgentToolkitDbContext + IConnectorCatalogStore, for
    ///    GET /api/v1/connector-catalog (build-agent-studio-ui's dispatch brief, Architect
    ///    decision (3)) - deliberately NOT the Toolkit's own AddAgentToolkit(configuration)
    ///    extension, which additionally wires the real/simulated HttpApiConnector, their Polly
    ///    retry/circuit-breaker policies, and an outbound-SSRF-checked HttpClient: machinery this
    ///    read-only catalog endpoint has no use for and that would saddle this Gateway process
    ///    with an unrelated "AgentToolkit" configuration section and outbound HTTP surface it
    ///    otherwise has no reason to own. Registering just the DbContext and the real
    ///    EfConnectorCatalogStore against it is the same "reference the real class directly,
    ///    never re-implement its query" discipline as EfPromotedWorkflowVersionResolver above -
    ///    it is the Toolkit's own, unmodified DbContext/store pair, not a second EF model.
    /// </remarks>
    public static IServiceCollection AddWebApiGatewayCore(this IServiceCollection services, IConfiguration configuration)
    {
        // Fail fast at startup, per security-agent review of this chunk: a missing connection
        // string must never silently fall back to a hardcoded local instance (with
        // TrustServerCertificate baked in) - that fallback belongs only in
        // appsettings.Development.json, never as an implicit code default, mirroring the identical
        // treatment Program.cs already applies to Jwt:SigningKeyBase64.
        var connectionString = configuration.GetConnectionString("Gateway");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Gateway is not configured. Set it via appsettings, an environment " +
                "variable, or user-secrets before starting this host.");
        }

        services.AddMultiTenancy(connectionString);
        services.AddWorkflowRegistry(configuration);

        services.AddDbContext<WebApiGatewayDbContext>(options =>
        {
            ((DbContextOptionsBuilder<WebApiGatewayDbContext>)options)
                .UseSqlServer(connectionString)
                .UseTenantAwareModelCaching();
        });

        services.Configure<DurableTaskDispatchOptions>(configuration.GetSection(DurableTaskDispatchOptions.SectionName));

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<DurableTaskDispatchOptions>>().Value;
            var settings = new SqlOrchestrationServiceSettings(connectionString, options.TaskHubName, options.SchemaName);
            return new SqlOrchestrationService(settings);
        });
        services.AddSingleton<IOrchestrationService>(sp => sp.GetRequiredService<SqlOrchestrationService>());
        services.AddSingleton<IOrchestrationServiceClient>(sp => sp.GetRequiredService<SqlOrchestrationService>());
        // No CLR type names on the wire. DTF's default converter writes "$type" naming this
        // assembly's WorkflowRunOrchestrationInput, which the Agent Runner (a separate deployable
        // that deliberately does not reference this project) cannot resolve, so every run failed
        // before its first node. Without "$type" the Runner binds its own WorkflowRunInput by
        // property name, which is the by-shape contract both files' headers describe.
        services.AddSingleton(sp => new TaskHubClient(
            sp.GetRequiredService<IOrchestrationServiceClient>(),
            new JsonDataConverter(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None })));
        services.AddHostedService<DurableTaskSchemaEnsureHostedService>();

        // Added 2026-10-30 (flat project scoping): EfWorkflowRunRepository now also takes the
        // Registry's connection string (same physical database, reused exactly like
        // EfPromotedWorkflowVersionResolver below) for ListAsync's optional project filter - a
        // factory registration rather than the parameterless AddScoped<T, TImpl>() this used before.
        services.AddScoped<IWorkflowRunRepository, EfWorkflowRunRepository>();
        services.AddScoped<IIdempotencyStore, EfIdempotencyStore>();

        // Added 2026-11-01 (Workflow Studio chat session persistence): registered right next to
        // this context's other EF-backed store, IIdempotencyStore, per this method's own pattern
        // of grouping every port backed by WebApiGatewayDbContext together.
        services.AddScoped<IChatSessionStore, EfChatSessionStore>();

        // Studio canvas per-workflow node layout (studio.WorkflowLayouts) - same context, same reason.
        services.AddScoped<IWorkflowLayoutStore, EfWorkflowLayoutStore>();

        // Studio collaboration: comments (studio.WorkflowComments), the audit feed (read-only over registry.*)
        // and the tenant-scoped member directory.
        services.AddScoped<IWorkflowCommentStore, EfWorkflowCommentStore>();
        services.AddScoped<IWorkflowAuditReader, EfWorkflowAuditReader>();
        services.AddScoped<ITenantUserDirectory, EfTenantUserDirectory>();

        // AddWorkflowRegistry registers IWorkflowDefinitionStore (which extends IWorkflowVersionReader
        // per its own ISP split), but never separately exposes IWorkflowVersionReader as its own
        // resolvable DI service type - registering it here, delegating to the same scoped
        // IWorkflowDefinitionStore instance, is this component's own narrow binding, not a change
        // to the Registry's own DI wiring.
        services.AddScoped<AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowVersionReader>(
            sp => sp.GetRequiredService<AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowDefinitionStore>());

        services.AddScoped<IPromotedWorkflowVersionResolver>(sp => new EfPromotedWorkflowVersionResolver(
            sp.GetRequiredService<AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowVersionReader>(),
            connectionString,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<EfPromotedWorkflowVersionResolver>>()));

        services.AddScoped<IRunQuotaGuard, MultiTenancyRunQuotaGuard>();
        services.AddScoped<IRunStartGate, SqlAppLockRunStartGate>();
        services.AddSingleton<RunReconcileThrottle>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IWorkflowRunDispatcher, DurableTaskWorkflowRunDispatcher>();
        // Run data leaves the Gateway only through the redacting reader (spec section 22, "Redaction"):
        // the shared Observability filter, reached through the Gateway's own adapter, wrapped around the
        // reconciling reader. Rerun reads stored input from the repository, never through this reader.
        services.AddScoped<IRunTextRedactionFilter, ObservabilityRunTextRedactionFilterAdapter>();
        services.AddScoped<IRunPayloadRedactor, RunPayloadRedactor>();
        services.AddScoped<DtfReconcilingWorkflowRunReader>();
        services.AddScoped<IWorkflowRunReader>(sp => new RedactingWorkflowRunReader(
            sp.GetRequiredService<DtfReconcilingWorkflowRunReader>(), sp.GetRequiredService<IRunPayloadRedactor>(),
            sp.GetRequiredService<IRunTraceSource>(), sp.GetRequiredService<IRunSecretMaskerFactory>()));

        // Live run view (GET /api/v1/runs/{id}/timeline): DTF history for per-node status, the
        // hitl approval row for "waiting on a person", composed by RunTimelineService.
        services.AddScoped<IRunTraceSource>(sp => new DurableTaskRunTraceSource(
            sp.GetRequiredService<TaskHubClient>(), connectionString, sp.GetRequiredService<IOptions<DurableTaskDispatchOptions>>().Value.SchemaName));
        services.AddScoped<IRunApprovalWaitReader>(_ => new EfRunApprovalWaitReader(connectionString));
        services.AddScoped<IRunTimelineService, RunTimelineService>();
        // Step details (GET /api/v1/runs/{id}/steps/{nodeId}): the same history plus the step cost ledger rows.
        services.AddScoped<IRunStepUsageReader>(_ => new SqlRunStepUsageReader(connectionString));
        services.AddScoped<ISecretAssetNameReader>(_ => new SqlSecretAssetNameReader(connectionString));
        services.AddScoped<IRunSecretMaskerFactory, RunSecretMaskerFactory>();
        services.AddScoped<IRunStepDetailsService, RunStepDetailsService>();

        // EnvironmentName is a struct, so the generic AddSingleton<TService> overloads (which
        // require a reference type) don't apply - the non-generic, Type+object overload accepts
        // a boxed struct instance directly, and DI unboxes it correctly when resolved as
        // EnvironmentName by WorkflowRunService's constructor.
        var servedEnvironment = new EnvironmentName(configuration["Gateway:Environment"] ?? "Dev");
        services.AddSingleton(typeof(EnvironmentName), servedEnvironment);

        services.AddScoped<IWorkflowRunService, WorkflowRunService>();
        // Section 22 (run operations): approvals client and inbox, cancel and run-again, the run list store.
        services.AddRunOperations(configuration, connectionString);

        // Step 8 - see this method's own remarks for why the full AddAgentToolkit() is not used.
        services.AddDbContext<AgentToolkitDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IConnectorCatalogStore, EfConnectorCatalogStore>();

        // Added 2026-10-29 (Tier 5, build-console-orchestrator-modules): the four Tier 4
        // orchestrator-console services, wired in as this Gateway's own composition root per each
        // chunk's own "the consuming host must register IPermissionChecker" instruction - the real,
        // canonical one comes from AddIdentityAccess below, and PermissionCheckerAdapters.cs bridges
        // the other three chunks' local mirror interfaces to it (see that file's header for why
        // three adapters are needed instead of one shared interface).
        services.AddProjectsService(connectionString);
        services.AddQueuesService(connectionString);
        services.AddAssetsService(configuration);
        services.AddIdentityAccess(connectionString);

        // build-agent-catalog (Tier 10): reusable Agent and Tool definitions. IPermissionChecker and
        // IProjectValidator are the host-owned ports, bridged to the canonical implementations here.
        services.AddAgentCatalog(connectionString, configuration);
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.IPermissionChecker, AgentCatalogPermissionCheckerAdapter>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.IProjectValidator, AgentCatalogProjectValidatorAdapter>();

        services.AddScoped<AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker, ProjectsPermissionCheckerAdapter>();
        services.AddScoped<AgentPlatform.QueuesService.Application.Interfaces.IPermissionChecker, QueuesPermissionCheckerAdapter>();
        services.AddScoped<AgentPlatform.AssetsService.Application.Interfaces.IPermissionChecker, AssetsPermissionCheckerAdapter>();
        // Project-validation ports (build-tenant-guards): bridge each service's local port to the real IProjectReader.
        services.AddScoped<AgentPlatform.QueuesService.Application.Interfaces.IProjectValidator, QueuesProjectValidatorAdapter>();
        services.AddScoped<AgentPlatform.AssetsService.Application.Interfaces.IProjectValidator, AssetsProjectValidatorAdapter>();

        services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.IPlatformMetricsService>(
            _ => new EfPlatformMetricsService(connectionString));

        // Added 2026-10-30: real GET /api/v1/approvals list backing - see IApprovalTaskListReader.cs's
        // own header for why this is read-only and does not touch the still-deferred ResolveAsync wiring.
        services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.IApprovalTaskListReader>(
            _ => new EfApprovalTaskListReader(connectionString));

        // Added 2026-11-01: real GET /api/v1/session/me backing (SessionController.cs) - fixes
        // Console's top-bar chrome rendering raw tenant/user GUIDs instead of their human-readable
        // names. Same cross-schema-read-over-the-shared-connection-string shape as
        // EfApprovalTaskListReader/EfPlatformMetricsService immediately above.
        services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.ISessionProfileReader>(
            sp => new EfSessionProfileReader(connectionString, sp.GetRequiredService<AgentPlatform.IdentityAccess.Application.Interfaces.IPersonaDefinitionReader>()));

        // Tenant switcher: the caller's own memberships and the dev-only sign-in directory (read-only
        // tenancy.* reads over the shared connection string, same shape as the session reader above).
        services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.ITenantMembershipReader>(
            _ => new EfTenantMembershipReader(connectionString));

        // Interim trigger-caller check for run start (see ITriggerCallerVerifier.cs); removed when
        // build-identity-provider adds allow-listed service clients.
        services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.ITriggerCallerVerifier>(
            _ => new EfTriggerCallerVerifier(connectionString));

        // Added 2026-10-30 (Workflow Studio AI chat): the real LLM Gateway pipeline, wired into
        // this host for the first time (previously only AgentRunner.Infrastructure called
        // AddLlmGateway). AddObservability() must run first (AddLlmGateway's own required call
        // order - see LlmGatewayServiceCollectionExtensions.cs's header); AddMultiTenancy already
        // ran above, satisfying the other half of that requirement. The cost ledger lives in the
        // same database as everything else in this Gateway, so the already-validated
        // "Gateway" connection string is reused rather than deriving a second one.
        //
        // Still no real Vault server reachable from this environment (no Docker daemon - see
        // docs/local-development.md's own honest "what needs Docker running" note), so this still
        // uses AddInMemoryProviderKeySecretStore rather than AddVaultProviderKeySecretStore - that
        // class's own header is explicit that it is "intended for local development and tests
        // standing in for a real Vault/Credential Broker deployment", which is exactly this. The
        // DoD's "never in appsettings or an environment variable committed anywhere" (see
        // IProviderKeySecretStore.cs's header) is a prohibition on COMMITTING a key to the repo,
        // not on dotnet user-secrets - the same local-only, never-committed bootstrap mechanism
        // VaultProviderKeyOptions.cs's own header describes for the Vault token itself. This
        // project's UserSecretsId ("agentplatform-web-api-gateway") was already set on this host's
        // csproj; WebApplication.CreateBuilder loads it automatically in Development, so a key set
        // via:
        //   dotnet user-secrets set "LlmProviderKeys:anthropic" "<key>" --project src/AgentPlatform.WebApiGateway.Api
        // never touches appsettings, an environment variable, or git, and is read here under the
        // "LlmProviderKeys" section. With no key set (the default, e.g. in CI or a fresh clone), the
        // dictionary stays empty exactly as before - a chat request genuinely reaches the real
        // Anthropic provider adapter and genuinely fails at the key-fetch step
        // (ProviderApiKeyDelegatingHandler -> KeyNotFoundException, wrapped by PollyCircuitBreakerGate
        // into LlmProviderCallException), which LlmGatewayService turns into a structured
        // LlmResponse { IsError: true, ErrorMessage: "No API key configured..." } - never a
        // fabricated completion. See WorkflowStudioChatController.cs for how that honest failure (or,
        // with a real key configured, a real completion) is surfaced to Console's chat panel.
        services.AddObservability(configuration);
        services.AddLlmGateway(configuration, connectionString);
        services.AddAnthropicProviderClient();

        var providerKeys = new Dictionary<string, string>();
        var anthropicApiKey = configuration["LlmProviderKeys:anthropic"];
        if (!string.IsNullOrWhiteSpace(anthropicApiKey))
        {
            providerKeys["anthropic"] = anthropicApiKey;
        }
        services.AddInMemoryProviderKeySecretStore(providerKeys);

        // Health checks against real dependencies, not just process liveness (§3 Deliverables).
        // Registered here, not in Program.cs, so RegistryReachabilityHealthCheck can take the
        // SAME already-validated connectionString directly (AddTypeActivatedCheck passes
        // constructor args without independent DI resolution) rather than re-deriving and
        // re-validating a connection string from IConfiguration a second, independent time.
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database")
            .AddTypeActivatedCheck<RegistryReachabilityHealthCheck>("registry-reachability", HealthStatus.Unhealthy, tags: Array.Empty<string>(), args: new object[] { connectionString });

        return services;
    }

    /// <summary>
    /// Registers everything section 22 (run operations) adds to the Gateway, in one place so a merge with other
    /// work on this file stays small: the real Approvals client, the approval inbox, cancel and run-again, and
    /// the run list store.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Supplies <c>Approvals:BaseAddress</c>.</param>
    /// <param name="connectionString">The platform database connection string the list store reads.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The run list store (joins run rows to workflow, project and trigger names; filters).
    /// 2. The Approvals client: it forwards the CALLER's bearer token (ICallerBearerToken, supplied by the Api
    ///    layer) to the Approvals API, under a hard timeout and a circuit breaker so a degraded Approvals API
    ///    cannot pile up blocked requests here. No retry: ResolveAsync is a write.
    /// 3. The inbox that enriches the tasks the Approvals service says the caller may see.
    /// 4. Cancel and run-again: one class implements both seams; the Gateway depends only on the interfaces.
    /// </remarks>
    public static IServiceCollection AddRunOperations(this IServiceCollection services, IConfiguration configuration, string connectionString)
    {
        services.AddScoped<IRunListStore>(_ => new SqlRunListStore(connectionString));

        var approvalsBaseAddress = configuration["Approvals:BaseAddress"] ?? "http://localhost:5299";
        services.AddHttpClient<IApprovalTaskService, HttpApprovalTaskService>(client => client.BaseAddress = new Uri(approvalsBaseAddress))
            .AddPolicyHandler(Polly.Policy.TimeoutAsync<HttpResponseMessage>(TimeSpan.FromSeconds(10)))
            .AddTransientHttpErrorPolicy(b => b.CircuitBreakerAsync(5, TimeSpan.FromSeconds(30)));
        services.AddScoped<IApprovalInbox, ApprovalInbox>();

        services.AddScoped<WorkflowRunCanceller>();
        services.AddScoped<IWorkflowRunCanceller>(sp => sp.GetRequiredService<WorkflowRunCanceller>());
        services.AddScoped<IWorkflowRunRerunner>(sp => sp.GetRequiredService<WorkflowRunCanceller>());

        return services;
    }
}
