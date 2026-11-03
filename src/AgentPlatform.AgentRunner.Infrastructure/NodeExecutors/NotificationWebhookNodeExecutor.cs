// File: NotificationWebhookNodeExecutor.cs
// The "notify.webhook" node type: sends a notification by POSTing a small JSON message to a
// webhook URL (Slack / Teams / any incoming-webhook receiver). The only real outbound channel in
// the platform today is the Agent Toolkit's HTTP connector, so this executor does NOT open its own
// HttpClient - it re-shapes the node into a "toolkit.http" POST and delegates to
// ToolkitActionNodeExecutor. That reuse is the point (A10 / SSRF): the target URL still passes
// through the Toolkit's outbound allowlist policy, the call still goes through the Credential
// Broker-backed session, the connector's timeout/retry/circuit-breaker still apply, and there is
// no second, un-audited egress path to keep secure.
//
// KNOWN LIMITATION (disclosed): the Toolkit connector builds request content as
// StringContent(body), i.e. Content-Type text/plain; charset=utf-8, and the executor passes no
// headers. Receivers that ignore the content type and parse the body (many do) work; receivers
// that strictly require application/json will reject it. Fixing it means letting the Toolkit
// connector set a JSON content type, which is outside the Agent Runner's remit.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;

/// <summary>Executes <c>notify.webhook</c> nodes by delegating a JSON POST to the Toolkit HTTP action executor.</summary>
public sealed class NotificationWebhookNodeExecutor : INodeExecutor
{
    /// <summary>The node type id; must match the Studio node type id exactly.</summary>
    public const string NodeType = "notify.webhook";

    private readonly ToolkitActionNodeExecutor _toolkitExecutor;

    /// <summary>Creates the executor over the Toolkit HTTP executor it delegates the actual send to.</summary>
    /// <param name="toolkitExecutor">The real Toolkit-backed HTTP action executor.</param>
    public NotificationWebhookNodeExecutor(ToolkitActionNodeExecutor toolkitExecutor)
    {
        _toolkitExecutor = toolkitExecutor;
    }

    /// <inheritdoc />
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Sends the notification.
    /// </summary>
    /// <param name="context">The node execution context; <c>WebhookUrl</c> and <c>Message</c> are required, <c>Title</c> optional.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Validate WebhookUrl/Message (a missing one is a Validation failure - never a silent no-op).
    /// 2. Build the JSON body {title?, text, runId, nodeId}; "text" is the field Slack and Teams
    ///    incoming webhooks read.
    /// 3. Delegate to ToolkitActionNodeExecutor with Method=POST so allowlist, credentials and
    ///    resilience policy are exactly those of any other Toolkit call; its Succeeded/Failed
    ///    result is returned as-is (so OnFailure edges and the retry policy work normally).
    /// </remarks>
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        if (!context.Properties.TryGetValue("WebhookUrl", out var url) || string.IsNullOrWhiteSpace(url))
        {
            return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "A 'notify.webhook' node must configure a non-empty 'WebhookUrl'."));
        }

        if (!context.Properties.TryGetValue("Message", out var message) || string.IsNullOrWhiteSpace(message))
        {
            return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, "A 'notify.webhook' node must configure a non-empty 'Message'."));
        }

        context.Properties.TryGetValue("Title", out var title);
        var body = JsonSerializer.Serialize(new
        {
            title = string.IsNullOrWhiteSpace(title) ? null : title,
            text = message,
            runId = context.RunId,
            nodeId = context.NodeId
        }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

        var delegated = context with
        {
            Properties = new Dictionary<string, string>
            {
                ["Url"] = url,
                ["Method"] = "POST",
                ["Body"] = body,
                ["ConnectorType"] = "HttpApi",
                ["ScopeName"] = "invoke"
            }
        };

        return _toolkitExecutor.ExecuteAsync(delegated, cancellationToken);
    }
}
