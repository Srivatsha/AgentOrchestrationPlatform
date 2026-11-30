// File: ToolkitActionNodeExecutorRealIntegrationTests.cs
// Composes THREE real, already-Approved chunks together for the first time, exactly as this
// chunk's own dispatch brief describes: a real Credential Broker checkout (via this chunk's own
// real HttpApiSessionProvider, against a real, separately-started AgentPlatform.CredentialBroker.Api
// process) and a real Agent Toolkit HttpApiConnector call (through the real SSRF-checked
// SocketsHttpHandler), against a real public HTTP target - all glued by this chunk's own real
// ToolkitActionNodeExecutor and ToolkitSessionHandleAdapter - never a fake standing in for any of
// them. This is this chunk's own "real (non-fake) implementation exercised end to end" proof for
// ISessionProvider/IConnectorRegistry/IToolConnector/ToolkitSessionHandleAdapter, composed together.
//
// TARGET CHOICE (found running this test against a local Kestrel target first): the real
// OutboundUrlAllowlistPolicy (build-agent-toolkit, already Approved) rejects every
// loopback/private/link-local resolved address UNCONDITIONALLY - "an allowlisted hostname that has
// been re-pointed at an internal address is still rejected here, not just at connect time" (that
// class's own remarks). A local test HTTP server bound to localhost/127.0.0.1/a LAN address can
// therefore never be a real Toolkit HTTP target, by design (this is the SSRF defense working
// correctly, not a bug). "api.github.com" is used here instead, matching that same already-Approved
// chunk's own real-connector integration test precedent (HttpApiConnectorContractTests.cs) for a
// real, public, always-available target this environment has outbound access to.
namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

/// <summary>Real end-to-end proof: Credential Broker checkout -&gt; Agent Toolkit HTTP call -&gt; a real public HTTP target, glued by the real <see cref="ToolkitActionNodeExecutor"/>.</summary>
[Collection(CredentialBrokerCollection.Name)]
public sealed class ToolkitActionNodeExecutorRealIntegrationTests : IAsyncLifetime
{
    private readonly CredentialBrokerProcessFixture _credentialBroker;
    private SqlTestSupport.RowSet? _rows; // holds the Test Isolation lock for the test (see SeedAsync): scope "invoke" and Approver users must be tenant-exclusive

    /// <summary>Nothing to prepare: the rows are made by each test and removed in <see cref="DisposeAsync"/> (xunit calls IAsyncLifetime, not IAsyncDisposable, on a test class).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the workflow and run this test seeded in the fixed Test Isolation tenant and releases its lock (their Running run would otherwise count against its active-run quota).</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync()
    {
        if (_rows is not null)
        {
            await _rows.DisposeAsync();
        }
    }

    /// <summary>Creates the test class with the collection-shared real Credential Broker process fixture every test method's own checkout needs.</summary>
    /// <param name="credentialBroker">The real, separately-started Credential Broker process this run's checkout is issued against.</param>
    public ToolkitActionNodeExecutorRealIntegrationTests(CredentialBrokerProcessFixture credentialBroker)
    {
        _credentialBroker = credentialBroker;
    }

    /// <summary>Real, seeded prerequisites this real checkout needs: a tenant, a workflow version, a CredentialScopeDeclaration authorizing "HttpApi"/"invoke", a quota row, and an execution.RunHistory row the checkout's own policy check reads.</summary>
    private async Task<(Guid RunId, Guid TenantId)> SeedRealRunAsync(bool declareScope)
    {
        _rows = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = FixedTestData.TestIsolation;
        await SqlTestSupport.SeedTenantQuotaAsync(connection, tenantId);

        var graphJson = SqlTestSupport.BuildGraphDocumentJson(
            "Start",
            new[] { new SqlTestSupport.GraphNodeSeed("Start", "toolkit.http", new Dictionary<string, string>()) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());
        var workflowVersionId = await SqlTestSupport.SeedWorkflowVersionAsync(connection, tenantId, $"agentrunner-it-workflow-{Guid.NewGuid():N}", graphJson, _rows);

        if (declareScope)
        {
            await SqlTestSupport.SeedCredentialScopeDeclarationAsync(connection, workflowVersionId, "HttpApi", "invoke");
        }

        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, workflowVersionId, _rows);
        return (runId, tenantId);
    }

    /// <summary>
    /// A real GET call through the real Toolkit/Runtime/Credential-Broker pipeline against a real
    /// public HTTP target succeeds, and the real session/lease/capacity-slot lifecycle is torn
    /// down cleanly (no exception on CloseAsync/RevokeAsync).
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_RealPipeline_SucceedsAgainstRealHttpTarget()
    {
        var (runId, tenantId) = await SeedRealRunAsync(declareScope: true);
        var configuration = AgentRunnerTestHostFactory.BuildConfiguration(
            taskHubName: $"agentrunner-it-{Guid.NewGuid():N}",
            credentialBrokerBaseAddress: _credentialBroker.BaseAddress,
            platformApiBaseAddress: "http://localhost:1");
        var provider = AgentRunnerTestHostFactory.BuildServiceProvider(configuration);

        var executor = provider.GetServices<INodeExecutor>().OfType<ToolkitActionNodeExecutor>().Single();

        var context = new NodeContext(
            RunId: runId,
            TenantId: tenantId,
            NodeId: "ExtractData",
            NodeType: ToolkitActionNodeExecutor.NodeType,
            Properties: new Dictionary<string, string> { ["Url"] = "https://api.github.com/zen", ["Method"] = "GET" },
            NodeVisitCount: 1,
            PreviousOutputPayloadJson: null,
            ExternalEventPayloadJson: null);

        var result = await executor.ExecuteAsync(context, CancellationToken.None);

        Assert.True(result.Status == NodeExecutionStatus.Succeeded, $"Expected Succeeded but got {result.Status}: category={result.ErrorCategory}, message={result.ErrorMessage}");
        Assert.Contains("\"statusCode\":200", result.OutputPayloadJson);
    }

    /// <summary>An unauthorized scope (no CredentialScopeDeclaration row) is denied by the real Credential Broker's own policy - proving this chunk never bypasses that already-Approved chunk's authorization check, and never even attempts the outbound call.</summary>
    [Fact]
    public async Task ExecuteAsync_ScopeNotDeclared_RealBrokerDeniesCheckout()
    {
        var (runId, tenantId) = await SeedRealRunAsync(declareScope: false);

        var configuration = AgentRunnerTestHostFactory.BuildConfiguration(
            taskHubName: $"agentrunner-it-{Guid.NewGuid():N}",
            credentialBrokerBaseAddress: _credentialBroker.BaseAddress,
            platformApiBaseAddress: "http://localhost:1");
        var provider = AgentRunnerTestHostFactory.BuildServiceProvider(configuration);
        var executor = provider.GetServices<INodeExecutor>().OfType<ToolkitActionNodeExecutor>().Single();

        var context = new NodeContext(
            RunId: runId,
            TenantId: tenantId,
            NodeId: "ExtractData",
            NodeType: ToolkitActionNodeExecutor.NodeType,
            Properties: new Dictionary<string, string> { ["Url"] = "https://api.github.com/zen" },
            NodeVisitCount: 1,
            PreviousOutputPayloadJson: null,
            ExternalEventPayloadJson: null);

        var result = await executor.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.CredentialFailure, result.ErrorCategory);
    }
}
