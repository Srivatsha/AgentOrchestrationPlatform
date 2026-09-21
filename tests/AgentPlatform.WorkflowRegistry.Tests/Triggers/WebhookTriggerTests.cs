// File: WebhookTriggerTests.cs
// Unit tests for WebhookTrigger, with a fake TriggerContext. Covers this chunk's Security
// checklist item directly: a webhook payload is never treated as due to fire without the caller
// authenticating first.

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Triggers;

/// <summary>Unit tests for <see cref="WebhookTrigger"/>.</summary>
public class WebhookTriggerTests
{
    /// <summary>The plaintext shared secret every fake trigger config in this file is hashed from.</summary>
    private const string Secret = "correct-horse-battery-staple";

    /// <summary>Computes the lowercase hex SHA-256 hash a webhook trigger's config would store
    /// for the given plaintext secret.</summary>
    private static string HashOf(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

    /// <summary>Builds a fake <see cref="TriggerContext"/> configured with <see cref="Secret"/>'s
    /// hash, and the given caller-provided secret/idempotency key.</summary>
    private static TriggerContext BuildContext(string? providedSecret, string? idempotencyKey = null) => new()
    {
        TriggerId = TriggerId.New(),
        WorkflowId = WorkflowId.New(),
        ConfigJson = $"{{\"sharedSecretHash\":\"{HashOf(Secret)}\"}}",
        EvaluationTimeUtc = DateTimeOffset.UtcNow,
        WebhookProvidedSecret = providedSecret,
        WebhookIdempotencyKey = idempotencyKey
    };

    /// <summary>A caller presenting the correct shared secret fires.</summary>
    [Fact]
    public async Task EvaluateAsync_WithCorrectSecret_Fires()
    {
        var trigger = new WebhookTrigger();

        var result = await trigger.EvaluateAsync(BuildContext(Secret));

        Assert.True(result.ShouldFire);
        Assert.False(result.Faulted);
    }

    /// <summary>A caller presenting the wrong secret faults and never fires.</summary>
    [Fact]
    public async Task EvaluateAsync_WithWrongSecret_FaultsAndDoesNotFire()
    {
        var trigger = new WebhookTrigger();

        var result = await trigger.EvaluateAsync(BuildContext("wrong-secret"));

        Assert.True(result.Faulted);
        Assert.False(result.ShouldFire);
    }

    /// <summary>A caller presenting no secret at all faults.</summary>
    [Fact]
    public async Task EvaluateAsync_WithNoSecretProvided_Faults()
    {
        var trigger = new WebhookTrigger();

        var result = await trigger.EvaluateAsync(BuildContext(providedSecret: null));

        Assert.True(result.Faulted);
    }

    /// <summary>A caller-supplied idempotency key becomes the fire key, so a retry with the same
    /// key can be deduplicated.</summary>
    [Fact]
    public async Task EvaluateAsync_WithIdempotencyKey_UsesItAsFireKey()
    {
        var trigger = new WebhookTrigger();

        var result = await trigger.EvaluateAsync(BuildContext(Secret, idempotencyKey: "caller-key-123"));

        Assert.True(result.ShouldFire);
        Assert.Equal("caller-key-123", result.FireKey);
    }

    /// <summary>A trigger with no configured secret hash can never authenticate a caller, and so
    /// always faults regardless of what secret is presented.</summary>
    [Fact]
    public async Task EvaluateAsync_WithNoConfiguredSecret_NeverAuthenticates()
    {
        var trigger = new WebhookTrigger();
        var context = new TriggerContext
        {
            TriggerId = TriggerId.New(),
            WorkflowId = WorkflowId.New(),
            ConfigJson = "{}",
            EvaluationTimeUtc = DateTimeOffset.UtcNow,
            WebhookProvidedSecret = Secret
        };

        var result = await trigger.EvaluateAsync(context);

        Assert.True(result.Faulted);
    }
}
