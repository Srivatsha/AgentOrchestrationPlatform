// File: WebhookHttpResponse.cs
// Wire-level response DTO for the webhook trigger endpoint - deliberately minimal, revealing only
// whether the call was accepted, never why a rejection happened (see WebhookEndpoints.cs's
// header for the authentication-failure-message discipline this mirrors).

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>Response body for an inbound webhook trigger call.</summary>
public sealed class WebhookHttpResponse
{
    /// <summary>Whether this call caused a new run to start.</summary>
    public bool Fired { get; set; }
}
