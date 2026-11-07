// File: AgentRunnerTestHostFactory.cs
// Builds a real DI container via THIS chunk's own real, production composition root
// (AddAgentRunnerInfrastructureCore) - never a hand-rolled parallel wiring - so every
// Infrastructure/ReplayTests test in this project resolves the exact same real
// INodeExecutor/IGraphInterpreter/ISessionProvider/etc. instances the real Worker host itself
// would, pointed at this test run's own dedicated Credential Broker/ApprovalsHitl/task-hub
// endpoints via configuration overrides alone - never a code fork between "what ships" and "what
// is tested."

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>Builds a real, fully-composed <see cref="IServiceProvider"/> for this chunk's own core services, configured for a test run's dedicated infrastructure endpoints.</summary>
public static class AgentRunnerTestHostFactory
{
    /// <summary>
    /// Builds the real <see cref="IConfiguration"/> this chunk's composition root reads, matching
    /// the shape of <c>AgentPlatform.AgentRunner.Worker</c>'s own <c>appsettings.json</c>/
    /// <c>appsettings.Development.json</c> merge, with this test run's own dedicated endpoints
    /// substituted in.
    /// </summary>
    /// <param name="taskHubName">A task-hub name dedicated to this test run/class, so concurrent test runs (and this project's own replay test, which hard-kills a real Worker process) never collide over the same DTF queue.</param>
    /// <param name="credentialBrokerBaseAddress">The real, dedicated Credential Broker Api instance this test run started.</param>
    /// <param name="approvalsHitlBaseAddress">The real, dedicated ApprovalsHitl endpoint this test run started (see <see cref="ApprovalsHitlTestHost"/>).</param>
    /// <param name="workItemLockTimeoutSeconds">Overrides the default 120s DTF work-item lock timeout - the replay test needs this short so a hard-killed Worker's abandoned lock is reclaimed quickly.</param>
    public static IConfiguration BuildConfiguration(
        string taskHubName,
        string credentialBrokerBaseAddress,
        string approvalsHitlBaseAddress,
        int workItemLockTimeoutSeconds = 120)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:AgentRunner"] = SqlTestSupport.ConnectionString,
            ["ConnectionStrings:Tenancy"] = SqlTestSupport.ConnectionString,
            ["DurableTask:TaskHubName"] = taskHubName,
            ["DurableTask:SchemaName"] = SqlTestSupport.DtfSchemaFor(taskHubName),
            ["DurableTask:WorkItemLockTimeoutSeconds"] = workItemLockTimeoutSeconds.ToString(),
            // NOTE: the real OutboundUrlAllowlistPolicy (build-agent-toolkit, already Approved)
            // rejects loopback/private/link-local addresses UNCONDITIONALLY, regardless of this
            // allowlist - "localhost"/"127.0.0.1" can never be a real Toolkit HTTP target (see
            // Infrastructure/ToolkitActionNodeExecutorRealIntegrationTests.cs's own header for how
            // this was found). "api.github.com" matches that same already-Approved chunk's own
            // real-connector integration test precedent (HttpApiConnectorContractTests.cs) for a
            // real, public, always-available target this environment has outbound access to.
            ["AgentToolkit:AllowedHosts:0"] = "api.github.com",
            ["AgentToolkit:MaxOutputCharacters"] = "4000",
            ["AgentToolkit:RequestTimeoutSeconds"] = "30",
            ["AgentToolkit:RetryCount"] = "1",
            ["AgentToolkit:CircuitBreakerFailureThreshold"] = "5",
            ["AgentToolkit:CircuitBreakerDurationOfBreakSeconds"] = "5",
            ["SessionCapacity:DefaultMaxConcurrentSessions"] = "5",
            ["LlmRouting:DefaultChainsByComplexityHint:default:0:ProviderId"] = "fake-provider",
            ["LlmRouting:DefaultChainsByComplexityHint:default:0:ModelId"] = "fake-model-v1",
            ["Observability:GeneralTraceExporter"] = "Null",
            ["Observability:LlmSpanExporter"] = "Null",
            ["CredentialBrokerBaseAddress"] = credentialBrokerBaseAddress,
            ["ApprovalsHitlBaseAddress"] = approvalsHitlBaseAddress,
            ["ServiceAuth:SigningKeyBase64"] = "c3ZjLWRldi1wbGFjZWhvbGRlci1rZXktbm90LWEtc2VjcmV0LTAwMDE=",
        };

        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    /// <summary>
    /// Builds a real, composed <see cref="IServiceProvider"/> via <see cref="AgentRunnerInfrastructureServiceCollectionExtensions.AddAgentRunnerInfrastructureCore"/> -
    /// this chunk's own production composition root, never a parallel test-only wiring.
    /// </summary>
    public static IServiceProvider BuildServiceProvider(IConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug());
        services.AddAgentRunnerInfrastructureCore(configuration);
        return services.BuildServiceProvider();
    }
}
