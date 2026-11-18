// File: SessionState.cs
// The lifecycle states an AgentSession moves through. Kept as its own small file (rather than
// folded into AgentSession.cs) because it is referenced by both AgentSession itself and by
// Infrastructure-level logging/diagnostics that should not need to pull in the entity's full
// behavior just to read a state name.

namespace AgentPlatform.AgentRuntime.Domain.Enums;

/// <summary>The lifecycle state of one <see cref="Entities.AgentSession"/>.</summary>
public enum SessionState
{
    /// <summary>Credential requested and/or connection being established; not yet usable.</summary>
    Opening = 0,

    /// <summary>Connection established, recording started (if required), usable for commands.</summary>
    Open = 1,

    /// <summary>Closed deterministically via <c>CloseAsync</c> - connection closed, credential revoked.</summary>
    Closed = 2,

    /// <summary>
    /// Force-closed because the credential lease's TTL was reached before <c>CloseAsync</c> was
    /// ever called - the enforcement path for "a session can never outlive its credential lease."
    /// </summary>
    Expired = 3,
}
