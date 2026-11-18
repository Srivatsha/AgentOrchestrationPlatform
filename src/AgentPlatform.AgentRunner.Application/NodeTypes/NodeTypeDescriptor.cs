// File: NodeTypeDescriptor.cs
// The shape of one node type's documentation, served by GET /api/v1/node-types and exported to the Studio
// parity fixture. A descriptor DESCRIBES what the Runner reads from a node (its Properties bag, its outputs, its
// retry and failure behaviour); it never configures anything, and node types are never editable at run time:
// a new node type is added by code (an executor, its registration, a descriptor and a Studio registry entry),
// following docs/extending-node-types-and-connectors.md.
// Pure data: no I/O, no clock, no randomness, so the catalog is deterministic and replay-safe.

namespace AgentPlatform.AgentRunner.Application.NodeTypes;

/// <summary>One property a node reads from its Properties bag.</summary>
/// <param name="Name">The property key exactly as the Runner reads it (PascalCase).</param>
/// <param name="Type">"string", "number" or "enum".</param>
/// <param name="Required">Whether an author must set it for the node to be valid.</param>
/// <param name="Bindable">True when the Runner resolves <c>{{ ... }}</c> bindings inside the value (matches NodeBindings.BindableKeys).</param>
/// <param name="Role">"input" (per-run data) or "config" (authored once, fixed for every run).</param>
/// <param name="Description">What the property does.</param>
/// <param name="DefaultValue">The value used when the property is absent, or null.</param>
/// <param name="AllowedValues">For an enum, the allowed values; otherwise null.</param>
/// <param name="EditableInStudio">Whether Workflow Studio's property editor offers the property today. False means the Runner reads it but Studio does not expose it yet.</param>
public sealed record NodePropertyDescriptor(
    string Name,
    string Type,
    bool Required,
    bool Bindable,
    string Role,
    string Description,
    string? DefaultValue = null,
    IReadOnlyList<string>? AllowedValues = null,
    bool EditableInStudio = true);

/// <summary>One field of the output a node produces.</summary>
/// <param name="Name">The JSON property name the Runner emits.</param>
/// <param name="Type">"string", "number", "boolean", "object" or "array".</param>
/// <param name="Description">What the field holds.</param>
public sealed record NodeOutputDescriptor(string Name, string Type, string Description);

/// <summary>How a node behaves when it fails and whether it can be retried.</summary>
/// <param name="RetrySupported">Whether the optional retry policy keys (MaxAttempts, BackoffSeconds, TimeoutSeconds) apply to the node.</param>
/// <param name="Retry">What retrying does for this type.</param>
/// <param name="Failure">What happens when the node fails: the error category and the failure route.</param>
public sealed record NodeBehaviourDescriptor(bool RetrySupported, string Retry, string Failure);

/// <summary>One limit that bounds a node.</summary>
/// <param name="Name">The limit's name.</param>
/// <param name="Value">The limit's value as text.</param>
/// <param name="Description">What the limit protects against.</param>
public sealed record NodeLimitDescriptor(string Name, string Value, string Description);

/// <summary>A worked example: the properties of a typical node of the type.</summary>
/// <param name="Title">What the example does.</param>
/// <param name="Properties">The node's Properties bag, key to text value (never a secret).</param>
public sealed record NodeExampleDescriptor(string Title, IReadOnlyDictionary<string, string> Properties);

/// <summary>Everything a developer or author needs to know about one node type.</summary>
/// <param name="Key">The node type key, exactly the string in a graph node and in the Studio registry (for example "toolkit.http").</param>
/// <param name="DisplayName">Human-readable name.</param>
/// <param name="Category">The canvas category used by Studio: action, decision, human or control.</param>
/// <param name="Group">The palette group: Actions, Logic, Human or Flow control.</param>
/// <param name="Description">What the node does, in plain words.</param>
/// <param name="ExecutionModel">"Activity" when an INodeExecutor runs it as a Durable Task activity, or "Orchestration" when the orchestrator interprets it inline (it needs timers, fan-out or sub-orchestration).</param>
/// <param name="Properties">The properties the Runner reads.</param>
/// <param name="Outputs">The fields the node outputs; empty when it produces nothing a later node could reference.</param>
/// <param name="Behaviour">Retry and failure behaviour.</param>
/// <param name="Limits">Limits that bound the node.</param>
/// <param name="Example">A worked example.</param>
/// <param name="AcceptsArtifactRef">True when a property of this node may hold the {"artifactRef":"..."} input binding (build-connector-framework D9): the Runner resolves it inside the node's activity. agent.invoke receives a summary (columns, row count, sample), never the full content. Every other node type refuses it with ARTIFACT_BINDING_NOT_SUPPORTED at draft validation and at promotion.</param>
public sealed record NodeTypeDescriptor(
    string Key,
    string DisplayName,
    string Category,
    string Group,
    string Description,
    string ExecutionModel,
    IReadOnlyList<NodePropertyDescriptor> Properties,
    IReadOnlyList<NodeOutputDescriptor> Outputs,
    NodeBehaviourDescriptor Behaviour,
    IReadOnlyList<NodeLimitDescriptor> Limits,
    NodeExampleDescriptor Example,
    bool AcceptsArtifactRef = false);
