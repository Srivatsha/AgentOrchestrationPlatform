// File: TelemetryAttributeNames.cs
// The ONE place every span attribute key the platform emits is defined (OpenInference, OpenTelemetry
// GenAI semantic conventions, and platform attributes). Component code and the OpenTelemetry adapter
// reference these constants instead of repeating string literals, so a rename or a vendor switch is a
// one-file change and a reviewer can read the full attribute vocabulary here.
//
// SAFETY RULE for this vocabulary: nothing in this file names a secret-bearing field. There is no
// attribute for a token, an API key, a provider key reference or id, a Vault path, a service-account
// secret, a principal claim set, a raw payload, or (by default) a prompt or response. A service
// account's client_id is allowed (PlatformCallerClientId). Do not add such an attribute here.

namespace AgentPlatform.Observability.Application.Telemetry;

/// <summary>Constant attribute keys for spans and the bounded tag keys for metrics.</summary>
public static class TelemetryAttributeNames
{
    // ---- OpenInference (spec section 9 step 6): the shape the LLM Gateway has always emitted. ----

    /// <summary>OpenInference: the model name used for the call.</summary>
    public const string OpenInferenceModelName = "llm.model_name";

    /// <summary>OpenInference: the provider name.</summary>
    public const string OpenInferenceProvider = "llm.provider";

    /// <summary>OpenInference: prompt token count.</summary>
    public const string OpenInferencePromptTokens = "llm.token_count.prompt";

    /// <summary>OpenInference: completion token count.</summary>
    public const string OpenInferenceCompletionTokens = "llm.token_count.completion";

    /// <summary>OpenInference: total token count.</summary>
    public const string OpenInferenceTotalTokens = "llm.token_count.total";

    /// <summary>Platform extension kept from the original emitter: call latency in milliseconds.</summary>
    public const string OpenInferenceLatencyMs = "llm.latency_ms";

    /// <summary>Platform extension kept from the original emitter: call cost in US dollars.</summary>
    public const string OpenInferenceCostUsd = "llm.cost_usd";

    /// <summary>OpenInference: the span kind attribute (value "LLM" for a model call).</summary>
    public const string OpenInferenceSpanKind = "openinference.span.kind";

    /// <summary>OpenInference span kind value for a model call.</summary>
    public const string OpenInferenceSpanKindLlm = "LLM";

    /// <summary>OpenInference: the (redacted) prompt text. Only present when content capture is switched on.</summary>
    public const string OpenInferenceInputValue = "input.value";

    /// <summary>OpenInference: the (redacted) completion text. Only present when content capture is switched on.</summary>
    public const string OpenInferenceOutputValue = "output.value";

    // ---- OpenTelemetry GenAI semantic conventions. ----

    /// <summary>GenAI: the operation name ("chat").</summary>
    public const string GenAiOperationName = "gen_ai.operation.name";

    /// <summary>GenAI: the provider/system name.</summary>
    public const string GenAiSystem = "gen_ai.system";

    /// <summary>GenAI: the model the caller asked for.</summary>
    public const string GenAiRequestModel = "gen_ai.request.model";

    /// <summary>GenAI: the model that answered.</summary>
    public const string GenAiResponseModel = "gen_ai.response.model";

    /// <summary>GenAI: input (prompt) tokens.</summary>
    public const string GenAiUsageInputTokens = "gen_ai.usage.input_tokens";

    /// <summary>GenAI: output (completion) tokens.</summary>
    public const string GenAiUsageOutputTokens = "gen_ai.usage.output_tokens";

    /// <summary>GenAI operation name value for a chat completion.</summary>
    public const string GenAiOperationChat = "chat";

    // ---- Platform attributes (bounded ones are also used as metric tags). ----

    /// <summary>The tenant that owns the call or run.</summary>
    public const string PlatformTenantId = "tenant.id";

    /// <summary>The project the call or run belongs to.</summary>
    public const string PlatformProjectId = "project.id";

    /// <summary>The user the call is attributed to.</summary>
    public const string PlatformUserId = "user.id";

    /// <summary>The run (span attribute only, NEVER a metric tag: unbounded).</summary>
    public const string PlatformRunId = "run.id";

    /// <summary>The node within the run (span attribute only, NEVER a metric tag: unbounded).</summary>
    public const string PlatformNodeId = "node.id";

    /// <summary>The node type (bounded; allowed as a metric tag).</summary>
    public const string PlatformNodeType = "node.type";

    /// <summary>The promoted workflow version being run.</summary>
    public const string PlatformWorkflowVersionId = "workflow.version.id";

    /// <summary>The call's cost in US dollars as a number.</summary>
    public const string PlatformCostUsd = "platform.cost.usd";

    /// <summary>The outcome of a run, node or call (bounded: succeeded, failed, cancelled, error, ok).</summary>
    public const string PlatformOutcome = "outcome";

    /// <summary>The tool name of a tool call.</summary>
    public const string PlatformToolName = "tool.name";

    /// <summary>The kind of an agent (Reasoning, Deterministic, External): a bounded code from ref.AgentKinds, allowed as a metric tag (build-agents-as-tools).</summary>
    public const string PlatformAgentKind = "agent.kind";

    /// <summary>How many levels below the workflow step's own agent a call is (0 to 3, bounded; build-agents-as-tools).</summary>
    public const string PlatformDelegationDepth = "delegation.depth";

    /// <summary>The connector type of a tool call.</summary>
    public const string PlatformConnectorType = "tool.connector_type";

    /// <summary>The trigger that fired (its id is a span attribute; never a metric tag).</summary>
    public const string PlatformTriggerId = "trigger.id";

    /// <summary>A service account's client id (safe to record; the secret is not).</summary>
    public const string PlatformCallerClientId = "caller.client_id";

    /// <summary>The error category of a failure (bounded set of category names).</summary>
    public const string PlatformErrorCategory = "error.category";

    /// <summary>Human-readable error text of an LLM call, redacted first.</summary>
    public const string ErrorMessage = "error.message";

    /// <summary>Metric tag: token direction, input or output.</summary>
    public const string TokenDirection = "direction";

    /// <summary>Metric tag: the model identifier.</summary>
    public const string MetricModel = "model";

    /// <summary>Metric tag: the provider identifier.</summary>
    public const string MetricProvider = "provider";

    /// <summary>HTTP server span attribute: the request method (stable OpenTelemetry semantic convention).</summary>
    public const string HttpRequestMethod = "http.request.method";

    /// <summary>HTTP server span attribute: the matched route template, never the raw path.</summary>
    public const string HttpRoute = "http.route";

    /// <summary>HTTP server span attribute: the response status code.</summary>
    public const string HttpResponseStatusCode = "http.response.status_code";

    /// <summary>Span attribute: the exception type name of a failure (a type name, never message text).</summary>
    public const string ErrorType = "error.type";

    /// <summary>Server span attribute dropped by the sanitizer (T12): the calling client's address.</summary>
    public const string ClientAddress = "client.address";

    /// <summary>Server span attribute dropped by the sanitizer (T12): the calling client's user agent.</summary>
    public const string UserAgentOriginal = "user_agent.original";

    /// <summary>The set of attribute keys that must never be used as a metric tag (unbounded cardinality).</summary>
    public static readonly IReadOnlySet<string> NeverMetricTags = new HashSet<string>(StringComparer.Ordinal)
    {
        PlatformRunId, PlatformNodeId, PlatformTriggerId, PlatformWorkflowVersionId, ErrorMessage, ErrorType,
    };
}
