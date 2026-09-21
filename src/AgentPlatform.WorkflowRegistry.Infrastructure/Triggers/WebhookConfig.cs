// File: WebhookConfig.cs
// The JSON shape of a Webhook trigger's registry.Triggers.ConfigJson. Only a SHA-256 hash of the
// shared secret is ever persisted - the plaintext secret is handed to the workflow author once,
// at trigger-creation time (a future Studio/Console concern), and never stored here, per this
// component's own Security checklist ("Webhook triggers authenticate the caller... before
// evaluating") demanding real authentication, not merely a stored plaintext value that would turn
// a schema read into a full credential leak.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;

/// <summary>The JSON configuration shape for a <c>"Webhook"</c>-type trigger.</summary>
public sealed class WebhookConfig
{
    /// <summary>Lowercase hex SHA-256 hash of the shared secret the caller must present.</summary>
    public string SharedSecretHash { get; set; } = string.Empty;
}
