// File: NodeErrorCategory.cs
// component-technical-specification.md §7's INodeExecutor.ExecuteAsync Steps text requires every
// failure be "wrapped into a typed NodeResult.Failure with an error category (Transient /
// ToolFailure / CredentialFailure / ...) so the orchestrator's retry policy can react
// appropriately - never let an exception escape uncategorized." This is that closed vocabulary.
// Kept in Domain (not Application) since it is core, execution-agnostic classification vocabulary
// every node executor and the orchestrator's own future retry policy shares - the same reasoning
// NodeOutcome.cs already documents for why the routing signal lives here.
namespace AgentPlatform.AgentRunner.Domain.Enums;

/// <summary>Why a node execution failed, so a caller (the orchestrator, a future retry policy) can react appropriately.</summary>
public enum NodeErrorCategory
{
    /// <summary>A transient failure (network blip, momentary target unavailability) - safe to retry.</summary>
    Transient,

    /// <summary>The target tool/connector rejected the call outright - retrying the identical call will not help.</summary>
    ToolFailure,

    /// <summary>The Credential Broker denied or could not issue the credential this node needed.</summary>
    CredentialFailure,

    /// <summary>The node's own input/configuration failed validation before any external call was attempted.</summary>
    Validation,

    /// <summary>A failure that does not fit any of the above categories.</summary>
    Unknown
}
