// File: NodeContextBackCompatTests.cs
// An in-flight TaskScheduled message recorded before build-run-status-sync carries a NodeContext with no
// Attempt/MaxAttempts. NOTE: DTF's converter yields 0/0 for the missing values (it ignores the record's
// parameter defaults of 1/1); that is equally safe. The worker deserializes activity input with DTF's JsonDataConverter; this proves
// such input still deserializes and get equal Attempt and MaxAttempts of at most 1, which is exactly the case in
// which NodeExecutionActivity writes neither Running (needs Attempt > 1 or an event payload) nor Retrying
// (needs Attempt < MaxAttempts).

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Models;

using DurableTask.Core.Serializing;

using Newtonsoft.Json;

using Xunit;

/// <summary>Back-compat of <see cref="NodeContext"/> through the engine's data converter.</summary>
public sealed class NodeContextBackCompatTests
{
    private const string OldShape =
        "{\"RunId\":\"11111111-1111-1111-1111-111111111111\",\"TenantId\":\"22222222-2222-2222-2222-222222222222\"," +
        "\"NodeId\":\"n1\",\"NodeType\":\"test.echo\",\"Properties\":{\"k\":\"v\"},\"NodeVisitCount\":1," +
        "\"PreviousOutputPayloadJson\":null,\"ExternalEventPayloadJson\":null}";

    /// <summary>Old-shape JSON deserializes with Attempt and MaxAttempts defaulted (0 and 0 under DTF's converter), so no status write is triggered.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OldShapeInput_DeserializesWithDefaultedAttempts_AndTriggersNoStatusWrite(bool gatewayStyleConverter)
    {
        var converter = gatewayStyleConverter
            ? new JsonDataConverter(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None })
            : JsonDataConverter.Default;

        var context = converter.Deserialize<NodeContext>(OldShape);

        Assert.NotNull(context);
        Assert.Equal("n1", context.NodeId);
        Assert.InRange(context.Attempt, 0, 1);
        Assert.Equal(context.Attempt, context.MaxAttempts);

        // The activity's two write conditions, restated: neither fires for this input.
        Assert.False(context.ExternalEventPayloadJson is not null || context.Attempt > 1);
        Assert.False(context.Attempt < context.MaxAttempts);
    }
}
