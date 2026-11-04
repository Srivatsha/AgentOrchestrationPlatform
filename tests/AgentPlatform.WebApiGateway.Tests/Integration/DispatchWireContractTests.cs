// File: DispatchWireContractTests.cs
// Pins what the Gateway actually writes into the Durable Task store for a new run, through the
// real production DI wiring. The Agent Runner is a separate deployable that binds this payload to
// its own WorkflowRunInput by property name, so a "$type" naming a Gateway type makes every run
// fail before its first node ("Error resolving type specified in JSON"). The Runner side of the
// same contract is covered by tests that dispatch through its DtfTestClient, which sends a
// type-name-free payload of a type the Runner does not know.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using DurableTask.Core;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Real-store tests for the orchestration input the Gateway dispatches.</summary>
public sealed class DispatchWireContractTests
{
    /// <summary>The stored input carries the two contract fields and no CLR type name.</summary>
    [Fact]
    public async Task DispatchAsync_StoresAnInputWithNoClrTypeName()
    {
        using var root = TestSupport.BuildServiceProvider();
        using var scope = root.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IWorkflowRunDispatcher>();
        var client = scope.ServiceProvider.GetRequiredService<TaskHubClient>();
        var runId = RunId.New();
        var versionId = new WorkflowVersionId(Guid.NewGuid());

        await dispatcher.DispatchAsync(runId, versionId, "{\"name\":\"hello\"}");

        var state = await client.GetOrchestrationStateAsync(runId.ToString());
        Assert.NotNull(state);
        var input = JObject.Parse(state.Input);
        Assert.Null(input["$type"]);
        Assert.Equal(versionId.Value, Guid.Parse(input.Value<string>("WorkflowVersionId")!));
        Assert.Equal("{\"name\":\"hello\"}", input.Value<string>("InputPayloadJson"));
    }
}
