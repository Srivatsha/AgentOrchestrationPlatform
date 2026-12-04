// File: AgentRunnerInfrastructureServiceCollectionExtensions.cs
// The single composition-root entry point the Worker host's Program.cs calls - mirrors every
// other Tier 2 component's own *ServiceCollectionExtensions. Split into a "core" half (the
// interpreter, every INodeExecutor, and every adapter onto the real Harness/Toolkit/Runtime/
// LlmGateway/ApprovalsHitl/WorkflowRegistry components this chunk composes for the first time)
// and a "worker host" half (the DTF TaskHubWorker dequeue loop itself) - a future thin Api shell
// over the same core (per the Project structure convention's note that this component may grow
// one) would call AddAgentRunnerInfrastructureCore alone, never the worker-host half.
//
// GATEWAY DISPATCH CONTRACT, all three constraints enforced here (see WorkflowOrchestration.cs's
// own header for the full rationale of each):
// (a) WorkflowOrchestration is registered via NameValueObjectCreator<TaskOrchestration>, under
//     OrchestrationName/OrchestrationVersion - never DefaultObjectCreator.
// (b) AgentRunnerOptions.TaskHubName defaults to "AgentPlatform" - the Gateway's own task hub.
// (c) WorkflowRunInput's shape (Infrastructure/Orchestration/WorkflowRunInput.cs) already matches
//     the Gateway's WorkflowRunOrchestrationInput field-for-field - nothing to wire here, but
//     asserted equal in this chunk's own integration test so a future edit cannot silently drift.
namespace AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;

using AgentPlatform.CredentialHosts.Infrastructure;
using Polly;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Options;
using AgentPlatform.AgentRuntime.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Infrastructure.DependencyInjection;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.Artifacts.Infrastructure;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using DurableTask.Core;
using DurableTask.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

/// <summary>Registers this component's Application/Infrastructure services and its composition of every real dependency chunk.</summary>
public static class AgentRunnerInfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers the graph interpreter, every real <see cref="INodeExecutor"/>, and every adapter
    /// this chunk composes onto the real Workflow Registry/Agent Harness/Agent Toolkit/Agent
    /// Runtime/LLM Gateway/Approvals-HITL components - everything both a Worker and a future thin
    /// Api shell need.
    /// </summary>
    /// <param name="services">The service collection to register into.</param>
    /// <param name="configuration">
    /// The host's configuration. Reads <c>ConnectionStrings:AgentRunner</c> (the shared
    /// <c>.\SRI\AgentPlatformDev</c> database every table this component reads/joins lives in),
    /// <c>DurableTask</c> (bound to <see cref="AgentRunnerOptions"/>), <c>AgentToolkit</c>,
    /// <c>LlmRouting</c>, <c>Observability</c>, <c>SessionCapacity</c>,
    /// <c>CredentialBrokerBaseAddress</c>, and <c>PlatformApi:BaseAddress</c> (the Platform API, where the internal approval-task routes live).
    /// </param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the shared connection string and bind AgentRunnerOptions (task hub name/schema).
    /// 2. Register the DTF SQL orchestration service/client and a TaskHubClient over it - shared by
    ///    every downstream adapter that needs to create or query orchestration instances
    ///    (DurableTaskWorkflowEventPublisher) as well as by the worker-host half below.
    /// 3. Register this component's own pure Application services (IEdgeConditionEvaluator,
    ///    IGraphInterpreter) and its real IWorkflowGraphSource (RegistryWorkflowGraphSource), and the
    ///    asset source, which requires IAssetSecretBindingAudit (AddRunnerAuditing) when it is resolved.
    /// 4. Compose Agent Runtime's real collaborators (ICredentialBrokerClient, capacity governor)
    ///    plus this chunk's own new "HttpApi" ISessionProvider (HttpApiSessionProvider) - see that
    ///    file's own header for why this is a NEW ISessionProvider, not an edit to Agent Runtime.
    /// 5. Register the real Agent Toolkit (AddAgentToolkit) for IConnectorRegistry/HttpApiConnector.
    /// 6. Register Observability + Multi-Tenancy (AddLlmGateway's own required call order) then the
    ///    real LLM Gateway (AddLlmGateway) plus a real, deterministic FakeLlmProviderClient - no
    ///    live provider key exists in this environment, per that class's own header.
    /// 7. Register the real Agent Harness (AddAgentHarness) plus this chunk's own
    ///    LlmGatewayClientAdapter/ToolkitInvokerAdapter onto it.
    /// 8. Register the real Approvals-HITL client (HttpApprovalTaskServiceClient) and this
    ///    component's own DurableTaskWorkflowEventPublisher.
    /// 9. Register every real INodeExecutor and INodeExecutorRegistry.
    /// </remarks>
    public static IServiceCollection AddAgentRunnerInfrastructureCore(this IServiceCollection services, IConfiguration configuration, string? environmentName = null)
    {
        environmentName ??= Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
        var connectionString = configuration.GetConnectionString("AgentRunner")
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

        services.Configure<AgentRunnerOptions>(configuration.GetSection(AgentRunnerOptions.SectionName));
        services.Configure<ConnectorCatalogRegistrationOptions>(configuration.GetSection(ConnectorCatalogRegistrationOptions.SectionName));

        // build-scale-baseline: Durable Task concurrency (AgentRunner:Orchestration:*). Resolved and validated NOW, while the host is composing, so an
        // out-of-range value refuses to start with a plain message; the hosted service logs the effective values.
        var effectiveConcurrency = OrchestrationConcurrencyOptions.Bind(configuration).Resolve(Environment.ProcessorCount);
        services.AddSingleton(effectiveConcurrency);

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AgentRunnerOptions>>().Value;
            var settings = new SqlOrchestrationServiceSettings(connectionString, options.TaskHubName, options.SchemaName)
            {
                WorkItemLockTimeout = TimeSpan.FromSeconds(options.WorkItemLockTimeoutSeconds),
                MaxActiveOrchestrations = effectiveConcurrency.MaxConcurrentOrchestrations,
                MaxConcurrentActivities = effectiveConcurrency.MaxConcurrentActivities
            };
            return new SqlOrchestrationService(settings);
        });
        services.AddSingleton<IOrchestrationService>(sp => sp.GetRequiredService<SqlOrchestrationService>());
        services.AddSingleton<IOrchestrationServiceClient>(sp => sp.GetRequiredService<SqlOrchestrationService>());
        services.AddSingleton(sp => new TaskHubClient(sp.GetRequiredService<IOrchestrationServiceClient>()));

        services.AddSingleton<IEdgeConditionEvaluator, EdgeConditionEvaluatorService>();
        services.AddSingleton<IGraphInterpreter, GraphInterpreterService>();
        services.AddSingleton<ISubWorkflowVersionResolver>(sp =>
            new RegistrySubWorkflowVersionResolver(
                connectionString,
                sp.GetRequiredService<IOptions<AgentRunnerOptions>>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RegistrySubWorkflowVersionResolver>>()));
        // build-platform-audit PA-F04: the audit port comes from AddRunnerAuditing (the Worker calls it); with it, every secret asset binding is recorded
        // before the value is handed over, and a failed record stops the binding. PA-F15: the port is REQUIRED here, so a host that composes this
        // core without AddPlatformAuditing + AddRunnerAuditing fails to resolve the asset source (and the DTF worker) instead of handing out secret
        // values unaudited.
        services.AddSingleton<IAssetValueSource>(sp =>
            new SqlAssetValueSource(
                connectionString,
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqlAssetValueSource>>(),
                sp.GetRequiredService<IAssetSecretBindingAudit>()));
        services.AddSingleton<IRunStatusRecorder>(_ => new SqlRunStatusRecorder(connectionString));
        // build-run-origin: this Runner's identity (config or a persisted file under the Runner data folder) and the writer of run-host records.
        services.AddSingleton(_ => RunnerIdentityResolver.Resolve(configuration));
        services.AddSingleton<IRunHostRecorder>(_ => new SqlRunHostRecorder(connectionString));
        services.AddSingleton<IWorkflowGraphSource>(sp =>
            new RegistryWorkflowGraphSource(connectionString, sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RegistryWorkflowGraphSource>>()));

        // Agent Runtime's own real collaborators, composed directly (not via AddAgentRuntime,
        // which would also register TcpLoopbackSessionProvider as ISessionProvider - this
        // component only ever needs the "HttpApi" target type's provider).
        services.Configure<SessionCapacityOptions>(configuration.GetSection(SessionCapacityOptions.SectionName));
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<SessionCapacityOptions>>().Value);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<ISessionCapacityGovernor, SemaphoreSessionCapacityGovernor>();

        // CC-F01: outside Development and Test the Broker address must be https (loopback http excepted); the host refuses to start otherwise.
        var credentialBrokerBaseAddress = AgentPlatform.AgentRuntime.Application.Options.BrokerAddressGuard.Require(
            configuration["CredentialBrokerBaseAddress"] ?? "http://localhost:8443", environmentName, "CredentialBrokerBaseAddress");
        // build-connector-credentials: the Broker authenticates every caller, so each request carries a Broker-audience service token minted per request for the
        // run's tenant (BrokerTokenHandler; the tenant comes from the ServiceCallScope the Runner establishes from the validated run context). Every call has a
        // hard timeout and a circuit breaker so a degraded Broker cannot pile up blocked activities; there is no automatic retry (a lease request is not idempotent).
        // The default HttpClient logging is removed: it writes request URLs, and nothing about a Broker call belongs in a log line beyond what the client logs itself.
        services.AddTransient<BrokerTokenHandler>();
        services.AddHttpClient<ICredentialBrokerClient, HttpCredentialBrokerClient>(client =>
            {
                client.BaseAddress = credentialBrokerBaseAddress;
            })
            .RemoveAllLoggers()
            .AddHttpMessageHandler<BrokerTokenHandler>()
            .AddPolicyHandler(Polly.Policy.TimeoutAsync<HttpResponseMessage>(TimeSpan.FromSeconds(15)))
            .AddTransientHttpErrorPolicy(b => b.CircuitBreakerAsync(5, TimeSpan.FromSeconds(30)));

        services.AddSingleton<HttpApiSessionProvider>();
        services.AddSingleton<ISessionProvider>(sp => sp.GetRequiredService<HttpApiSessionProvider>());

        services.AddAgentToolkit(configuration, connectionString); // SE-D04: the fixed protections (loopback only in Development) follow the registered IHostEnvironment only, else Production
        services.AddDocumentReading(configuration); // build-pdf-document-reading: the Documents/read_document runtime (its own extension).
        services.AddTableReading(configuration); // build-tabular-file-reading: options, reader, gate, scoping helper and the fail-closed audit default for file.read_table.
        // build-connection-wizard part B (W34): EXACTLY ONE relational login source per host. The Broker-leased SQL login is the source in every environment; the Windows integrated source replaces it
        // ONLY when the environment is exactly Development AND RelationalEngine:AllowIntegratedSecurity is true. A failure of the chosen source never falls through to the other.
        services.AddSingleton<AgentPlatform.RelationalEngine.Application.Login.IDatabaseLoginSource>(sp =>
        {
            var environment = sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.EnvironmentName ?? "Production"; // SE-D04: never a configuration key
            var integrated = string.Equals(environment, "Development", StringComparison.Ordinal) && configuration.GetValue<bool>("RelationalEngine:AllowIntegratedSecurity");
            if (integrated)
            {
                return Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<AgentPlatform.RelationalEngine.Infrastructure.Login.IntegratedSecurityLoginSource>(sp);
            }

            var leases = sp.GetRequiredService<AgentPlatform.AgentRuntime.Application.Interfaces.ICredentialBrokerClient>();
            return new BrokerDatabaseLoginSource(
                leases,
                leases as AgentPlatform.AgentRuntime.Application.Interfaces.IProbeCredentialBrokerClient ?? throw new InvalidOperationException("The Broker client does not support probe leases."),
                sp.GetRequiredService<AgentPlatform.CredentialHosts.Domain.ICredentialHostPolicy>(),
                sp.GetRequiredService<AgentPlatform.RelationalEngine.Application.Details.IRelationalLoginTargetReader>(),
                sp.GetService<IDatabaseLoginDeliveryAudit>() ?? new UnavailableDatabaseLoginDeliveryAudit(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BrokerDatabaseLoginSource>>());
        });
        AgentPlatform.RelationalEngine.Infrastructure.DependencyInjection.RelationalEngineServiceCollectionExtensions.AddRelationalEngine(services, configuration); // build-data-engine-relational: the Relational engine (its own extension).
        // build-email-intake: the intake cycle, mailbox jobs and their stores (the hosted services are added by AddAgentRunnerWorkerHost; EmailIntake:Enabled gates them), and
        // the Broker-backed mailbox credential source (run-less lease per cycle or job, host decision first, exact shape, delivery audit, revoke on dispose).
        AgentPlatform.AgentRunner.Infrastructure.EmailIntake.EmailIntakeRunnerComposition.AddEmailIntakeRunner(services, configuration, environmentName, connectionString);

        AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection.BrowserEngineServiceCollectionExtensions.AddBrowserEngine(services, configuration); // build-browser-engine: the Browser engine (its own extension).

        services.AddObservability(configuration);
        var tenancyConnectionString = configuration.GetConnectionString("Tenancy") ?? connectionString;
        services.AddMultiTenancy(tenancyConnectionString);
        services.AddLlmGateway(configuration, connectionString);
        // Scripted FAKE_TOOL_CALL: prompt directives are honoured only when LlmGateway:FakeProvider:AllowScriptedToolCalls is true
        // (tests, and the Worker's appsettings.Development.json); never in base configuration.
        var allowScriptedToolCalls = configuration.GetValue<bool>("LlmGateway:FakeProvider:AllowScriptedToolCalls");
        services.AddSingleton<ILlmProviderClient>(new FakeLlmProviderClient("fake-provider", allowScriptedToolCalls: allowScriptedToolCalls));
        // The real provider clients, so a tenant's routing table (llm.Routes) can name them. They hold no key:
        // each call carries the key the Gateway resolved for the run's project (project key, then tenant default),
        // and a call with no usable key is refused with ProviderKeyMissing. Nothing is fetched at startup.
        // Optional base-address overrides (a corporate proxy, or an in-process stub in tests): LlmGateway:Anthropic:BaseAddress and
        // LlmGateway:OpenAi:BaseAddress. Operator configuration only, validated to https (loopback http allowed), never from a request.
        services.AddAnthropicProviderClient(ProviderBaseAddress(configuration, "LlmGateway:Anthropic:BaseAddress"));
        services.AddOpenAiProviderClient(ProviderBaseAddress(configuration, "LlmGateway:OpenAi:BaseAddress"));
        services.Configure<LlmRoutingOptions>(configuration.GetSection(LlmRoutingOptions.SectionName));

        // Read-only connector/operation availability from the operations catalog: the toolkit.http node and the harness tool path
        // consult it before opening any session (platform built-ins only, fail closed).
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Interfaces.IConnectorAvailabilityReader>(_ =>
            new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectorAvailabilityReader(connectionString));

        services.AddAgentHarness();
        services.AddSingleton<IRunAttributionReader>(sp => new SqlRunAttributionReader(connectionString, sp.GetRequiredService<TimeProvider>()));
        // build-project-connections D4: the early project link gate, over the same platform connection string; the link read is fresh on every call (no cache).
        services.AddSingleton<IProjectConnectionLinkGate>(sp => new SqlProjectConnectionLinkGate(
            connectionString, sp.GetRequiredService<IRunAttributionReader>(), sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqlProjectConnectionLinkGate>>()));
        // build-project-connections R3-B5: the plain "login not in the vault" message needs the login name and frozen pair of the run's link (fresh read) and the logical entry name in the form the Broker's backend
        // reads (CredentialLogins:VaultEntryForm, a non-secret setting that must match the Broker). The name is never logged or put in a span; it appears only in the node's error.
        services.AddSingleton<ILinkLoginReader>(sp => new SqlLinkLoginReader(
            connectionString, sp.GetRequiredService<IRunAttributionReader>(), sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqlLinkLoginReader>>()));
        services.AddSingleton<IVaultEntryNamer>(_ => new SharedNamingVaultEntryNamer(AgentPlatform.Secrets.Domain.VaultEntryForms.Parse(configuration[AgentPlatform.Secrets.Domain.VaultEntryForms.SettingKey])));
        services.AddSingleton<ILlmClient, LlmGatewayClientAdapter>();
        services.AddSingleton<IToolInvoker, ToolkitInvokerAdapter>();

        var platformApiBaseAddress = configuration["PlatformApi:BaseAddress"] ?? "http://localhost:5000";
        // The Runner authenticates to the Platform API (internal routes) with a short-lived service token for the
        // run's tenant (ServiceTokenHandler), signed with a key separate from the Gateway's. Every
        // call has a hard timeout and a circuit breaker so a degraded Platform API cannot pile up
        // blocked activities; there is deliberately NO automatic retry on the POSTs (task creation is
        // not idempotent - the executor documents its own replay behaviour).
        services.Configure<ServiceAuthOptions>(configuration.GetSection(ServiceAuthOptions.SectionName));
        services.AddSingleton<ServiceTokenIssuer>();
        services.AddTransient<ServiceTokenHandler>();
        services.AddHttpClient<IApprovalTaskService, HttpApprovalTaskServiceClient>(client =>
            {
                client.BaseAddress = new Uri(platformApiBaseAddress);
            })
            .AddHttpMessageHandler<ServiceTokenHandler>()
            .AddPolicyHandler(Polly.Policy.TimeoutAsync<HttpResponseMessage>(TimeSpan.FromSeconds(15)))
            .AddTransientHttpErrorPolicy(b => b.CircuitBreakerAsync(5, TimeSpan.FromSeconds(30)));
        // build-queue-dispatch: the Add to queue and Read queue items steps reach a queue ONLY through the Platform API (service token, hard timeout, circuit breaker, no automatic retry:
        // the server's insert is idempotent per run, node and iteration, so the executors may retry the one transient code safely). The Runner never writes queues.* tables.
        services.AddHttpClient<IQueueDispatchClient, HttpQueueDispatchClient>(client =>
            {
                client.BaseAddress = new Uri(platformApiBaseAddress);
            })
            .AddHttpMessageHandler<ServiceTokenHandler>()
            .AddPolicyHandler(Polly.Policy.TimeoutAsync<HttpResponseMessage>(TimeSpan.FromSeconds(15)))
            .AddTransientHttpErrorPolicy(b => b.CircuitBreakerAsync(5, TimeSpan.FromSeconds(30)));
        services.AddSingleton<IWorkflowEventPublisher, DurableTaskWorkflowEventPublisher>();

        // ToolkitActionNodeExecutor is registered as its own concrete type AND as an INodeExecutor
        // forwarding to that same instance, so NotificationWebhookNodeExecutor can reuse the
        // Toolkit's egress path (allowlist, credentials, resilience) without a second instance.
        services.AddSingleton<ToolkitActionNodeExecutor>();
        services.AddSingleton<INodeExecutor>(sp => sp.GetRequiredService<ToolkitActionNodeExecutor>());
        services.AddSingleton<INodeExecutor, NotificationWebhookNodeExecutor>();
        services.AddSingleton<INodeExecutor, HarnessActionNodeExecutor>();

        // agent.invoke: the Agent Catalog's read contracts and SQL stores (read only; the writers and the
        // caller-context services belong to the Gateway and are deliberately not registered here), the
        // pinned-agent loader, and the executor. One registration; the registry finds it by node type.
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.IAgentCatalogStore>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlAgentCatalogStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.IToolCatalogStore>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlToolCatalogStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.IAgentCatalogReader, AgentPlatform.AgentCatalog.Application.Services.AgentCatalogReader>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.IToolCatalogReader, AgentPlatform.AgentCatalog.Application.Services.ToolCatalogReader>();
        // The tenant's tool-call maximum (read per run inside the activity, never cached) and the platform defaults it falls back to.
        var catalogLimits = new AgentPlatform.AgentCatalog.Application.Services.AgentCatalogLimits();
        configuration.GetSection(AgentPlatform.AgentCatalog.Application.Services.AgentCatalogLimits.SectionName).Bind(catalogLimits);
        services.AddSingleton(catalogLimits);
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.ITenantAgentSettingsStore>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlTenantAgentSettingsStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.ITenantAgentSettingsService, AgentPlatform.AgentCatalog.Application.Services.TenantAgentSettingsService>();
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.PinnedAgentLoader>();
        // build-agents-as-tools (17.1b-1): the Runner registers the catalog stores it needs one by one (not AddAgentCatalog): the delegate pin graph reader, the pin rules, the Agent Card reads (the loader asks
        // for the cards of a version's delegates), the kind reader (start-up check), then the agent-call contract: the Local adapter, the registry that picks an adapter by Kind, the call-row writer, the
        // audit seam (fail-closed until AddRunnerAuditing replaces it) and the shared request builder the Local adapter uses for every nested callee.
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Delegation.IDelegationGraphReader>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlDelegationGraphReader(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Services.IDelegationValidator, AgentPlatform.AgentCatalog.Application.Services.DelegationValidator>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Delegation.IAgentDelegateCatalog, AgentPlatform.AgentCatalog.Application.Services.AgentDelegateCatalog>();
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Delegation.IAgentKindReader>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlAgentKindReader(connectionString));
        services.Configure<AgentPlatform.AgentRunner.Infrastructure.Options.AgentDelegationOptions>(configuration.GetSection(AgentPlatform.AgentRunner.Infrastructure.Options.AgentDelegationOptions.SectionName));
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentCalls.IRunAgentCallRecorder>(sp => new SqlRunAgentCallRecorder(connectionString, sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqlRunAgentCallRecorder>>()));
        services.TryAddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentCalls.IAgentDelegationAudit, UnavailableAgentDelegationAudit>();
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentCalls.IAgentCallTransport, AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.LocalAgentCallTransport>();
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentCalls.AgentCallTransportRegistry>();
        services.AddSingleton(sp => new AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.AgentRunBuilder(
            sp.GetRequiredService<IConnectorRegistry>(), sp.GetRequiredService<AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.AgentRunBuilder>>(),
            sp.GetService<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.DefinitionToolRuntime>(), sp.GetService<AgentPlatform.Artifacts.Application.Interfaces.IArtifactContentReader>(),
            sp.GetService<IRunAttributionReader>(), sp.GetService<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.ReadDocumentRuntime>(), sp.GetService<AgentPlatform.AgentContracts.IJsonSchemaValidator>(),
            sp.GetService<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.CapabilityActionPlanner>(), sp.GetService<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.CapabilityActionRuntime>(),
            sp.GetRequiredService<AgentPlatform.AgentRunner.Infrastructure.AgentCalls.AgentCallTransportRegistry>()));
        services.AddSingleton(sp => new AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.AgentDelegationServices(
            sp.GetRequiredService<AgentPlatform.AgentRunner.Infrastructure.AgentCalls.IRunAgentCallRecorder>(),
            sp.GetRequiredService<AgentPlatform.AgentRunner.Infrastructure.AgentCalls.IAgentDelegationAudit>()));
        // build-capabilities-17b: capability actions. The capability list is read from ref.CapabilityCodes and ref.CapabilityOperations (cached 60 s), the argument shapes from the operations catalog;
        // the planner decides what the model is offered, the runtime serves each call through the same project link gate and engine rules as tools. Reference data and ids only; no secret.
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Models.ICapabilityCatalogReader>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlCapabilityCatalogReader(connectionString));
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.ExternalServices.ICapabilityOperationSchemaReader>(_ => new AgentPlatform.AgentRunner.Infrastructure.ExternalServices.SqlCapabilityOperationSchemaReader(connectionString));
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.CapabilityActionPlanner>();
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.CapabilityActionRuntime>();

        // build-connector-framework: the definition path. Definition versions, connections and revisions are read by id and tenant; the manifest is
        // re-validated by the one shared validator; the HTTP engine and the artifact store (encrypted, Runner only) complete the path.
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.IConnectorDefinitionStore>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectorDefinitionStore(connectionString));
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.IConnectionStore>(_ => new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectionStore(connectionString));
        services.AddSingleton<AgentPlatform.AgentToolkit.Application.Manifests.ConnectorManifestValidator>();
        services.AddArtifactsForRunner(configuration, connectionString, environmentName);
        services.AddSingleton<RunnerArtifactSink>();
        services.AddSingleton<AgentPlatform.AgentToolkit.Application.Definitions.IResultArtifactSink>(sp => sp.GetRequiredService<RunnerArtifactSink>());
        services.AddSingleton<AgentPlatform.AgentToolkit.Application.Definitions.IBinaryArtifactSink>(sp => sp.GetRequiredService<RunnerArtifactSink>());
        services.AddSingleton<AgentPlatform.BrowserEngine.Application.Execution.ISecureValueLeaser, BrokerSecureValueLeaser>(); // build-browser-engine: secure text leases (BE-C22), bound to the browser connection
        services.AddSingleton<AgentPlatform.BrowserEngine.Application.Execution.ICredentialAssetResolver>(_ => new SqlCredentialAssetResolver(connectionString)); // build-destination-simplification: secure text types a Credential asset
        services.AddSingleton<AgentPlatform.BrowserEngine.Application.Execution.IBrowserUploadResolver, RunnerBrowserUploadResolver>(); // build-browser-engine: uploads only from this run's artifacts (BE-C43)
        services.AddSingleton(sp => AgentPlatform.AgentToolkit.Infrastructure.Security.ConnectorEgressPolicy.Build(configuration, sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.EnvironmentName ?? "Production")); // SE-D04
        // build-destination-simplification (binding rule): the Runner's host decision service over its own platform connection string. It reads connection revisions only (a credential
        // goes only to the approved revision's destination); DefinitionToolRuntime asks it before any lease and for every page, the connection test worker before the probe lease.
        services.AddCredentialHostPolicy(connectionString);
        // SE-D05: the platform's own endpoints are refused by RESOLVED address and port too (an IP literal or another alias): one shared PlatformEndpointSet (the Toolkit, the browser engine
        // and the mailbox policy read it) whose names, and the host's interface addresses for wildcard listen ports, are resolved at start-up and every few minutes.
        services.AddPlatformEndpointAddressRefresh(configuration.AsEnumerable());
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.DefinitionToolRuntime>();

        // Test connection (D11), in the execution zone: the probe, the claim worker and the artifact purge's lease.
        services.AddSingleton<AgentPlatform.AgentToolkit.Infrastructure.ExternalServices.ConnectionProbe>();
        services.AddSingleton(sp => new ConnectionTestWorker(
            connectionString,
            sp.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.IConnectionStore>(),
            sp.GetRequiredService<AgentPlatform.AgentToolkit.Infrastructure.ExternalServices.ConnectionProbe>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ConnectionTestWorker>>(),
            sp.GetService<AgentPlatform.AgentToolkit.Application.Manifests.ConnectorManifestValidator>(),
            // build-connector-credentials part 3: the run-less probe lease rides the same typed Broker client (token handler, timeout, breaker) as the run leases.
            sp.GetService<AgentPlatform.AgentRuntime.Application.Interfaces.ICredentialBrokerClient>() as AgentPlatform.AgentRuntime.Application.Interfaces.IProbeCredentialBrokerClient,
            sp.GetService<AgentPlatform.AgentRunner.Application.Interfaces.IConnectorSecretDeliveryAudit>(),
            sp.GetService<AgentPlatform.CredentialHosts.Domain.ICredentialHostPolicy>(),
            sp.GetService<AgentPlatform.AgentRunner.Application.Interfaces.IConnectorFetchAudit>(),
            // build-browser-connection-wizard A2: the Browser start-page probe (kind BrowserOpen); the engine composes it, and it answers BROWSER_UNAVAILABLE while the engine is not registered.
            sp.GetService<AgentPlatform.BrowserEngine.Infrastructure.Sessions.IBrowserStartPageProbe>()));
        // build-connection-wizard (5.4): import a spec by URL is fetched HERE, never by the Platform API (C27); no credential is ever attached.
        services.AddSingleton(sp => new SpecImportWorker(
            connectionString,
            sp.GetRequiredService<System.Net.Http.IHttpClientFactory>(),
            sp.GetRequiredService<AgentPlatform.AgentToolkit.Application.Interfaces.IOutboundUrlAllowlistPolicy>(),
            sp.GetRequiredService<AgentPlatform.AgentToolkit.Application.Manifests.BaseUrlPolicy>(),
            sp.GetRequiredService<AgentPlatform.AgentToolkit.Application.Manifests.IConnectorImporter>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SpecImportWorker>>(),
            sp.GetService<AgentPlatform.AgentRunner.Application.Interfaces.IConnectorFetchAudit>()));
        AgentPlatform.Coordination.Infrastructure.CoordinationServiceCollectionExtensions.AddCoordinationLeaseTiming(services, configuration);
        services.AddSingleton<AgentPlatform.Coordination.Application.IDistributedLeaseFactory>(_ => new AgentPlatform.Coordination.Infrastructure.SqlDistributedLeaseFactory(connectionString));
        // Agent contracts (ADR 0002): the shared JSON Schema validator (one stateless BCL implementation) and the pure data.transform node.
        services.AddSingleton<AgentPlatform.AgentContracts.IJsonSchemaValidator>(AgentPlatform.AgentContracts.JsonSchemaValidator.Default);
        services.AddSingleton<INodeExecutor, DataTransformNodeExecutor>();
        // build-calculate-step: transform.calculate, named values from expressions over bindings (the shared, pure expression engine; also what the Harness will call later).
        services.TryAddSingleton<AgentPlatform.Expressions.Application.IExpressionCalculator, AgentPlatform.Expressions.Application.ExpressionCalculator>();
        services.AddSingleton<INodeExecutor, CalculateNodeExecutor>();
        services.AddSingleton<INodeExecutor, AgentInvokeNodeExecutor>();
        // build-router-step (17.1a): agent.router, a pinned agent picks one drawn line; the choice is recorded by this activity, so the orchestrator never calls the model on replay.
        services.AddSingleton<INodeExecutor, AgentRouterNodeExecutor>();
        // tool.run: a pinned, Published tool run directly. It reuses PinnedToolBinding and DefinitionToolRuntime (the agent tool-call path); only
        // the loader is new (one tool version, with the project scope rule).
        services.AddSingleton<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.PinnedToolLoader>();
        services.AddSingleton<INodeExecutor, ToolRunNodeExecutor>();
        services.AddSingleton<INodeExecutor, AddToQueueNodeExecutor>(); // build-queue-dispatch: queue.add_item (one item per row, own project's queue only)
        services.AddSingleton<INodeExecutor, ReadQueueItemsNodeExecutor>(); // build-queue-dispatch: queue.read_items (read only)
        services.AddSingleton<INodeExecutor, ReadTableNodeExecutor>(); // build-tabular-file-reading: file.read_table (CSV or xlsx artifact to rows)
        // build-send-email-step: email.send. The connection's approved send facts and the send-once record are read and written over the platform connection string; the SMTP login is leased from the
        // Broker per send (BrokerSmtpLoginSource); the sender is the MailKit adapter (SmtpMailSender) over the one fixed-protections policy the intake composition registered. The audit is the
        // fail-closed default until AddRunnerAuditing replaces it with the platform audit writer.
        services.AddSingleton<IMailSendConnectionReader>(_ => new SqlMailSendConnectionReader(connectionString));
        services.AddSingleton<IEmailSendStore>(_ => new SqlEmailSendStore(connectionString));
        services.TryAddSingleton<IEmailSendAudit, UnavailableEmailSendAudit>();
        services.AddSingleton<ISmtpLoginSource, BrokerSmtpLoginSource>();
        services.TryAddSingleton<AgentPlatform.EmailIntake.Application.IMailSender>(sp => new AgentPlatform.EmailIntake.MailKit.SmtpMailSender(sp.GetRequiredService<AgentPlatform.EmailIntake.Application.MailboxTargetPolicy>()));
        services.AddSingleton<INodeExecutor, EmailSendNodeExecutor>();
        services.AddSingleton<INodeExecutor, DecisionNodeExecutor>();
        services.AddSingleton<INodeExecutor, HumanApprovalNodeExecutor>();
        services.AddSingleton<INodeExecutor, TerminalNodeExecutor>();
        services.AddSingleton<INodeExecutorRegistry, DefaultNodeExecutorRegistry>();

        return services;
    }

    /// <summary>Reads an optional provider base address from configuration.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="key">The configuration key.</param>
    /// <returns>The absolute address, or null when the key is not set.</returns>
    /// <exception cref="InvalidOperationException">When the value is set but is not an absolute URL.</exception>
    private static Uri? ProviderBaseAddress(IConfiguration configuration, string key)
    {
        var text = configuration[key];
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var address)
            ? address
            : throw new InvalidOperationException($"{key} must be an absolute URL.");
    }

    /// <summary>
    /// Registers the DTF <see cref="TaskHubWorker"/> itself - the orchestration/activity dequeue
    /// loop - and the hosted service that starts/stops it. Only the Worker's composition root
    /// calls this.
    /// </summary>
    /// <param name="services">The service collection to register into; must already have <see cref="AddAgentRunnerInfrastructureCore"/> applied.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register LoadGraphActivity/NodeExecutionActivity/WorkflowOrchestration as singletons, so
    ///    their constructor-injected dependencies are resolved once by DI.
    /// 2. Build a TaskHubWorker over the shared IOrchestrationService, registering
    ///    WorkflowOrchestration via NameValueObjectCreator&lt;TaskOrchestration&gt;(OrchestrationName,
    ///    OrchestrationVersion, instance) - constraint (a) from this chunk's pre-start review;
    ///    DefaultObjectCreator would register under the CLR type name instead, leaving every
    ///    Gateway-scheduled run unclaimed forever.
    /// 3. Register AgentRunnerWorkerHostedService.
    /// </remarks>
    public static IServiceCollection AddAgentRunnerWorkerHost(this IServiceCollection services)
    {
        services.AddSingleton<LoadGraphActivity>();
        // One run-span tracker per process (build-opentelemetry): node and end-of-run activities share it so a run's spans line up.
        services.AddSingleton(RunSpanTracker.Shared);
        services.AddSingleton<NodeExecutionActivity>();
        services.AddSingleton<ResolveSubWorkflowActivity>();
        services.AddSingleton<ResolveAssetsActivity>();
        services.AddSingleton<RunCleanupActivity>();
        services.AddSingleton<RecordRunEndActivity>();
        services.AddSingleton<RecordRunHostActivity>();
        services.AddHostedService<RunnerIdentityStartupLogger>();
        // build-agents-as-tools: every Available agent kind must have an agent-call adapter (the HasRuntime pattern); refuses to start otherwise.
        services.AddHostedService<AgentPlatform.AgentRunner.Infrastructure.AgentInvoke.AgentKindAdapterStartupCheck>();
        services.AddSingleton<WorkflowOrchestration>();

        services.AddSingleton(sp =>
        {
            var orchestrationService = sp.GetRequiredService<IOrchestrationService>();
            var worker = new TaskHubWorker(orchestrationService);

            var workflowOrchestrationInstance = sp.GetRequiredService<WorkflowOrchestration>();
            worker.AddTaskOrchestrations(new ObjectCreator<TaskOrchestration>[]
            {
                new NameValueObjectCreator<TaskOrchestration>(
                    WorkflowOrchestration.OrchestrationName,
                    WorkflowOrchestration.OrchestrationVersion,
                    workflowOrchestrationInstance)
            });

            worker.AddTaskActivities(new TaskActivity[]
            {
                sp.GetRequiredService<LoadGraphActivity>(),
                sp.GetRequiredService<NodeExecutionActivity>(),
                sp.GetRequiredService<ResolveSubWorkflowActivity>(),
                sp.GetRequiredService<ResolveAssetsActivity>(),
                sp.GetRequiredService<RunCleanupActivity>(),
                sp.GetRequiredService<RecordRunEndActivity>(),
                sp.GetRequiredService<RecordRunHostActivity>()
            });

            return worker;
        });

        // The Runner's runtime connectors register themselves in the connector catalog at start. Registered BEFORE the DTF worker's
        // hosted service so a healthy start has the catalog current before any run is dequeued (hosted services start in order).
        // A failure is logged and never crash-loops the Runner (see ConnectorCatalogRegistrationHostedService).
        services.AddSingleton<ConnectorCatalogRegistrationHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<ConnectorCatalogRegistrationHostedService>());
        services.AddHostedService<AgentRunnerWorkerHostedService>();

        // Connection tests are claimed here, never in the Platform API; the artifact purge runs under a SQL lease (one instance at a time).
        services.AddHostedService<ConnectionTestHostedService>();
        // build-connection-wizard part B (W40): relational Test and Discover jobs are claimed here, never in the Platform API (a host with no platform connection string has no job store: the worker idles).
        services.AddSingleton<RelationalJobWorker>();
        services.AddHostedService<RelationalJobHostedService>();
        // build-email-intake: the intake worker (SQL lease per intake) and the mailbox Test/Discover jobs; both idle unless EmailIntake:Enabled is true.
        services.AddHostedService<AgentPlatform.EmailIntake.Infrastructure.EmailIntakeHostedService>();
        services.AddHostedService<AgentPlatform.EmailIntake.Infrastructure.MailboxJobHostedService>();
        services.AddHostedService<SpecImportHostedService>();
        services.AddHostedService<ArtifactPurgeHostedService>();
        services.AddHostedService<ArtifactStoreStatusLogger>();

        return services;
    }
}
