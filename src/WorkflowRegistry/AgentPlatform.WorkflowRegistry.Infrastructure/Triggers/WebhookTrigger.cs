// File: WebhookTrigger.cs
// The second required ITrigger implementation. Deliberately does NOT implement IPollableTrigger:
// a webhook trigger only ever evaluates in response to an inbound request, via
// ITriggerScheduler.FireWebhookTriggerAsync - the scheduler's polling loop never touches it, per
// this component's own Do-not list boundary between "polled" and "invoked" trigger kinds.
//
// Authentication happens inside EvaluateAsync, before the fire decision is made, per this
// component's Security checklist: "Do not accept a webhook trigger's payload without
// authenticating the caller first (shared secret or mTLS)." A constant-time comparison
// (CryptographicOperations.FixedTimeEquals) is used for the hash comparison specifically to avoid
// a timing side-channel on the secret check.

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;

/// <summary>Event-driven <see cref="ITrigger"/> fired by an authenticated inbound webhook call.</summary>
public sealed class WebhookTrigger : ITrigger
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <inheritdoc />
    public string TriggerType => "Webhook";

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Deserialize context.ConfigJson into WebhookConfig; a missing secret hash faults - a
    ///    webhook trigger with no configured secret can never authenticate a caller, so it can
    ///    never fire, rather than defaulting to "no authentication required."
    /// 2. Reject a request with no provided secret outright.
    /// 3. Hash the provided secret with SHA-256 and compare it to the stored hash using a
    ///    constant-time comparison - never a plain string/array equality, which would leak
    ///    timing information about how many leading bytes matched.
    /// 4. On a mismatch, fault with a generic message (never revealing whether the trigger id or
    ///    the secret was the problem).
    /// 5. On a match, fire using the caller-supplied idempotency key if present; otherwise a
    ///    freshly generated key, which means an at-least-once retry with no idempotency key
    ///    cannot be deduplicated - documented, not hidden, since it is the caller's choice not to
    ///    supply one.
    /// </remarks>
    public Task<TriggerResult> EvaluateAsync(TriggerContext context)
    {
        WebhookConfig? config;
        try
        {
            config = System.Text.Json.JsonSerializer.Deserialize<WebhookConfig>(context.ConfigJson, JsonOptions);
        }
        catch (System.Text.Json.JsonException ex)
        {
            return Task.FromResult(TriggerResult.Fault($"Webhook trigger configuration is not valid JSON: {ex.Message}"));
        }

        if (config is null || string.IsNullOrWhiteSpace(config.SharedSecretHash))
        {
            return Task.FromResult(TriggerResult.Fault("Webhook trigger has no configured shared secret and can never authenticate a caller."));
        }

        if (string.IsNullOrEmpty(context.WebhookProvidedSecret))
        {
            return Task.FromResult(TriggerResult.Fault("Webhook authentication failed."));
        }

        var providedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(context.WebhookProvidedSecret))).ToLowerInvariant();
        var storedHashBytes = Encoding.UTF8.GetBytes(config.SharedSecretHash.ToLowerInvariant());
        var providedHashBytes = Encoding.UTF8.GetBytes(providedHash);

        var matches = storedHashBytes.Length == providedHashBytes.Length &&
                      CryptographicOperations.FixedTimeEquals(storedHashBytes, providedHashBytes);

        if (!matches)
        {
            return Task.FromResult(TriggerResult.Fault("Webhook authentication failed."));
        }

        var fireKey = string.IsNullOrWhiteSpace(context.WebhookIdempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : context.WebhookIdempotencyKey;

        return Task.FromResult(TriggerResult.Fire(fireKey));
    }
}
