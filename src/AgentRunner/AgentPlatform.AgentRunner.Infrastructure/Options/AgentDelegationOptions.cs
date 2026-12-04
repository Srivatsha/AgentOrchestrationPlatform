// File: AgentDelegationOptions.cs
// build-agents-as-tools (queue step 17.1b-1). Runner settings for agents calling other agents. The depth limit and the kinds are data (a tenant setting and ref.AgentKinds); this holds only the
// per-callee time limit, which is configuration so an operator can tune it without a release.

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Settings for delegated agent calls.</summary>
public sealed class AgentDelegationOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "AgentDelegation";

    /// <summary>How long one called agent may run before it is stopped and its caller gets a tool error (TIMED_OUT); the step's own timeout still covers the whole tree. Default 300 seconds, at least 1.</summary>
    public int CalleeTimeoutSeconds { get; set; } = 300;
}
