// File: ToolkitInvokerAdapterRealIntegrationTests.cs
// Real end-to-end proof for ToolkitInvokerAdapter (the Agent Harness's IToolInvoker port, adapted
// onto the real Agent Toolkit/Runtime/Credential-Broker pipeline) - that file's own header claims
// this coverage; this is where it is actually delivered, the same real-Credential-Broker-process +
// real-public-HTTP-target pattern ToolkitActionNodeExecutorRealIntegrationTests.cs already
// establishes. SCOPE NOTE (same as that adapter's own header): the sample workflow's own Harness
// nodes never produce a mid-turn tool call (FakeLlmProviderClient never returns one), so this
// adapter is never exercised via the sample workflow path itself - this test is this chunk's own
// deliberate, direct proof that the adapter works for real regardless.
namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

/// <summary>Exercises the real <see cref="ToolkitInvokerAdapter"/> against the real Credential Broker + Agent Toolkit pipeline, over a real public HTTP target.</summary>
[Collection(CredentialBrokerCollection.Name)]
public sealed class ToolkitInvokerAdapterRealIntegrationTests : IAsyncLifetime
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

    /// <summary>Creates the test class with the collection-shared real Credential Broker process fixture this adapter's own real pipeline call needs.</summary>
    /// <param name="credentialBroker">The real, separately-started Credential Broker process this run's checkout is issued against.</param>
    public ToolkitInvokerAdapterRealIntegrationTests(CredentialBrokerProcessFixture credentialBroker)
    {
        _credentialBroker = credentialBroker;
    }

    /// <summary>A real tool call through the real Toolkit/Runtime/Credential-Broker pipeline, dispatched exactly the way a Harness tool-call loop would, succeeds against a real public HTTP target.</summary>
    [Fact]
    public async Task InvokeAsync_RealPipeline_SucceedsAgainstRealHttpTarget()
    {
        _rows = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = FixedTestData.TestIsolation;
        await SqlTestSupport.SeedTenantQuotaAsync(connection, tenantId);
        var graphJson = SqlTestSupport.BuildGraphDocumentJson(
            "Start",
            new[] { new SqlTestSupport.GraphNodeSeed("Start", "harness.turn", new Dictionary<string, string>()) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());
        var workflowVersionId = await SqlTestSupport.SeedWorkflowVersionAsync(connection, tenantId, $"agentrunner-it-workflow-{Guid.NewGuid():N}", graphJson, _rows);
        await SqlTestSupport.SeedCredentialScopeDeclarationAsync(connection, workflowVersionId, "HttpApi", "invoke");
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, workflowVersionId, _rows);

        var configuration = AgentRunnerTestHostFactory.BuildConfiguration(
            taskHubName: $"agentrunner-it-{Guid.NewGuid():N}",
            credentialBrokerBaseAddress: _credentialBroker.BaseAddress,
            platformApiBaseAddress: "http://localhost:1");
        var provider = AgentRunnerTestHostFactory.BuildServiceProvider(configuration);
        var sut = provider.GetRequiredService<IToolInvoker>();

        var request = new ToolInvocationRequest(
            RunId: runId,
            ToolCallId: "call-1",
            ToolName: "HttpApi",
            ArgumentsJson: """{"method":"GET","url":"https://api.github.com/zen"}""");

        // The Broker client authenticates for the run's tenant; in production the node activity establishes this scope from the validated run context.
        ToolInvocationResult result;
        using (AgentPlatform.AgentRunner.Infrastructure.ExternalServices.ServiceCallScope.ForTenant(tenantId))
        {
            result = await sut.InvokeAsync(request, CancellationToken.None);
        }

        Assert.True(result.Succeeded, $"Expected success but got ErrorKind={result.ErrorKind}");
        Assert.Equal("call-1", result.ToolCallId);
        Assert.Contains("\"statusCode\":200", result.ResultJson);
    }
}
