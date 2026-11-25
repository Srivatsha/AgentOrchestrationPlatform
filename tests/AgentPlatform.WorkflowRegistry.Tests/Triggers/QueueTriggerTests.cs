// File: QueueTriggerTests.cs
// Unit tests for QueueTrigger (build-queue-consumer): an evaluation NEVER fires, whatever the configuration, the clock or the webhook inputs. A Queue trigger is driven by the queue worker
// only; this is the guard that the scheduler loop and the anonymous webhook route can never start a run through one. No database.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Triggers;

/// <summary>Unit tests for <see cref="QueueTrigger"/>.</summary>
public class QueueTriggerTests
{
    private static TriggerContext Context(string configJson, string? providedSecret = null) => new()
    {
        TriggerId = TriggerId.New(),
        WorkflowId = WorkflowId.New(),
        ConfigJson = configJson,
        EvaluationTimeUtc = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero),
        WebhookProvidedSecret = providedSecret,
        WebhookIdempotencyKey = providedSecret is null ? null : "key-1",
        WebhookPayload = providedSecret is null ? null : "{}",
    };

    /// <summary>A VALID configuration never returns Fire (nor a fire key); it answers a fault that says the queue worker starts the runs.</summary>
    [Fact]
    public async Task EvaluateAsync_ForAValidConfiguration_NeverFires()
    {
        var config = new QueueTriggerConfig(Guid.NewGuid(), 3).ToJson();

        var result = await new QueueTrigger().EvaluateAsync(Context(config));

        Assert.False(result.ShouldFire);
        Assert.Null(result.FireKey);
        Assert.True(result.Faulted);
    }

    /// <summary>Webhook inputs change nothing: with no secret, a wrong secret, and even a secret whose hash is (wrongly) present in the configuration and supplied correctly, the trigger never fires.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("wrong-secret")]
    [InlineData("the-correct-secret")]
    public async Task EvaluateAsync_IgnoresWebhookInputs_IncludingACorrectSecret(string? secret)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("the-correct-secret"))).ToLowerInvariant();
        var queueId = Guid.NewGuid();
        var config = $"{{\"queueId\":\"{queueId}\",\"maxConcurrency\":2,\"sharedSecretHash\":\"{hash}\"}}";

        var result = await new QueueTrigger().EvaluateAsync(Context(config, secret));

        Assert.False(result.ShouldFire);
        Assert.Null(result.FireKey);
    }

    /// <summary>An invalid configuration never fires either, and says the configuration is not valid.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("{\"queueId\":\"00000000-0000-0000-0000-000000000000\",\"maxConcurrency\":1}")]
    public async Task EvaluateAsync_ForAnInvalidConfiguration_NeverFires(string config)
    {
        var result = await new QueueTrigger().EvaluateAsync(Context(config));

        Assert.False(result.ShouldFire);
        Assert.True(result.Faulted);
    }
}
