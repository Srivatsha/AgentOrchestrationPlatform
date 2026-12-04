// File: AgentScopeCollector.cs
// Pure walk over the pinned agent graph: which credential scopes can a pinned agent version, and every agent
// version it may call through delegate pins, ask the Credential Broker for? The tools' scopes come from the pinned
// tool versions and the capabilities' scopes from their connections' Active credential pairs, never from anything a
// model supplies. The same collector feeds the promotion panel, the validator and the declaration, so they agree.

using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Application.Services;

/// <summary>Collects the credential scopes of a pinned agent version and of the agent versions reachable from it through delegate pins.</summary>
public static class AgentScopeCollector
{
    /// <summary>The hard maximum of delegation levels below the workflow step (ADR 0007 section 11.1); the pinned agent itself is level 0.</summary>
    public const int HardMaxDepth = 3;

    /// <summary>Lists the delegate version ids of one resolved level, so a caller can resolve the next level from the Catalog.</summary>
    /// <param name="level">The versions at the current level, already resolved.</param>
    /// <returns>The delegate version ids of the given versions (distinct, unfiltered).</returns>
    public static IReadOnlyList<Guid> DelegatesOf(IEnumerable<ResolvedAgentPin> level) =>
        level.SelectMany(p => p.DelegateVersionIds ?? Array.Empty<Guid>()).Distinct().ToList();

    /// <summary>Collects the scopes for one pinned agent version.</summary>
    /// <param name="rootVersionId">The agent version a node pins.</param>
    /// <param name="pins">Every resolved version of the pinned graph, keyed by version id (the roots and their delegates).</param>
    /// <param name="capabilityPairs">The Active credential pair of each connection a capability names, keyed by connection id; a connection that is missing (another tenant, archived, no pair) adds nothing.</param>
    /// <returns>The distinct (target type, scope) pairs.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk breadth first from the root (level 0), with a visited set so a repeat or a cycle counts once, and stop following delegate pins below level 3.
    /// 2. A version that is absent from the pins (missing, or another tenant's) adds nothing and is not followed.
    /// 3. A delegate that is not Published adds nothing and is not followed (publish refuses such a pin; the root is judged by the validator).
    /// 4. For each reachable version add the pair of every pinned tool that needs a credential, and the pair of every declared capability's connection that has one.
    /// </remarks>
    public static IReadOnlyCollection<(string TargetType, string ScopeName)> Collect(
        Guid rootVersionId,
        IReadOnlyDictionary<Guid, ResolvedAgentPin> pins,
        IReadOnlyDictionary<Guid, (string TargetType, string ScopeName)>? capabilityPairs = null)
    {
        var scopes = new HashSet<(string, string)>();
        var seen = new HashSet<Guid> { rootVersionId };
        var current = new List<Guid> { rootVersionId };
        for (var depth = 0; depth <= HardMaxDepth && current.Count > 0; depth++)
        {
            var next = new List<Guid>();
            foreach (var id in current)
            {
                if (!pins.TryGetValue(id, out var pin) || (depth > 0 && !pin.IsPublished))
                {
                    continue;
                }

                foreach (var tool in pin.Tools.Where(t => t.CredentialTargetType is not null && t.CredentialScopeName is not null))
                {
                    scopes.Add((tool.CredentialTargetType!, tool.CredentialScopeName!));
                }

                foreach (var connectionId in pin.CapabilityConnectionIds ?? Array.Empty<Guid>())
                {
                    if (capabilityPairs is not null && capabilityPairs.TryGetValue(connectionId, out var pair))
                    {
                        scopes.Add(pair);
                    }
                }

                foreach (var delegateId in pin.DelegateVersionIds ?? Array.Empty<Guid>())
                {
                    if (seen.Add(delegateId))
                    {
                        next.Add(delegateId);
                    }
                }
            }

            current = next;
        }

        return scopes;
    }
}
