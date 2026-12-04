// File: DelegationRules.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 sections 5 and 11.1, amendment A2). The pure rules about the "agents this agent may call" pin graph, with no I/O: the stable refusal
// codes, the hard depth maximum, and three graph walks over a snapshot the Application layer loads from the database:
//   * FindNotReadOnly: a called agent may only read and decide, so a callee (or any agent reachable through ITS delegates) that has a pinned write tool, a declared write capability, or
//     anything that can ask a person is refused. The walk keeps a visited set, so a loop in the data cannot spin it, and a version missing from the snapshot fails closed.
//   * HasCycle: the pin graph below a version must not loop back on itself.
//   * MaxDepth: the longest chain of delegates below a version, counted in levels below the lead (the lead itself is level 0).
// A snapshot holds ids and flags only, never a prompt, a schema, a secret or a name.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>The stable refusal codes of the delegate pin rules (the error body carries them as "code").</summary>
public static class DelegationCodes
{
    /// <summary>The callee version is not Published, or its agent is archived.</summary>
    public const string NotPublished = "DELEGATE_NOT_PUBLISHED";

    /// <summary>The callee version does not exist in the caller's tenant (a missing and a foreign version look the same).</summary>
    public const string NotFound = "DELEGATE_NOT_FOUND";

    /// <summary>The callee's agent belongs to another project than the caller's (and is not tenant-wide).</summary>
    public const string OtherProject = "DELEGATE_OTHER_PROJECT";

    /// <summary>The callee lacks an input or an output schema, so it has no typed contract to offer.</summary>
    public const string NoSchema = "DELEGATE_NO_SCHEMA";

    /// <summary>An agent version was pinned as its own delegate (or a version of the same agent).</summary>
    public const string SelfPin = "DELEGATE_SELF_PIN";

    /// <summary>The callee, or an agent it can reach through its delegates, writes or can ask a person.</summary>
    public const string NotReadOnly = "DELEGATE_NOT_READ_ONLY";

    /// <summary>Run time only: the callee could not be checked for read-only (its declared capabilities could not be planned), so the call is refused (fail closed) without saying it writes.</summary>
    public const string Unverified = "DELEGATE_UNVERIFIED";

    /// <summary>The pin graph holds a cycle (publish only).</summary>
    public const string Cycle = "DELEGATION_CYCLE";

    /// <summary>The pin graph below the version is deeper than the tenant's limit.</summary>
    public const string Depth = "DELEGATION_DEPTH";

    /// <summary>The pin graph is too large to check, so it is refused (fail closed).</summary>
    public const string GraphTooLarge = "DELEGATION_GRAPH_TOO_LARGE";

    /// <summary>The depth setting is outside 1 to the hard maximum.</summary>
    public const string DepthSettingInvalid = "DELEGATION_DEPTH_SETTING_INVALID";
}

/// <summary>The limits on delegation that stay in code (the tenant setting may only lower the default).</summary>
public static class DelegationLimits
{
    /// <summary>The hard maximum of levels below the lead (ADR 0007 section 11.1; the database CHECK matches it). Never raised by a setting.</summary>
    public const int HardMaxDepth = 3;

    /// <summary>The depth a tenant has when it never set one.</summary>
    public const int DefaultMaxDepth = 3;

    /// <summary>True when the value is a valid tenant depth setting (1 to the hard maximum).</summary>
    /// <param name="depth">The proposed value.</param>
    /// <returns>True for 1, 2 or 3.</returns>
    public static bool IsValidSetting(int depth) => depth >= 1 && depth <= HardMaxDepth;
}

/// <summary>Why a delegate is not read-only.</summary>
public enum NotReadOnlyReason
{
    /// <summary>A pinned tool writes.</summary>
    WriteTool,

    /// <summary>A declared capability allows a write operation (or secure text, or is unknown to the list).</summary>
    WriteCapability,

    /// <summary>The version has a step that can ask a person.</summary>
    AsksPerson,

    /// <summary>A version on the path could not be read, so it cannot be shown to be read-only.</summary>
    Unchecked,
}

/// <summary>One agent version in a pin-graph snapshot: only what the walks need.</summary>
/// <param name="VersionId">The agent version.</param>
/// <param name="AgentId">Its agent.</param>
/// <param name="Delegates">The versions it pins as delegates.</param>
/// <param name="HasWriteTool">True when a pinned tool writes.</param>
/// <param name="HasWriteCapability">True when a declared capability allows a write (decided by the Application layer from the capability list).</param>
/// <param name="CanAskPerson">True when the version has anything that can ask a person (the generic hook; nothing sets it today).</param>
public sealed record DelegationGraphNode(
    Guid VersionId,
    Guid AgentId,
    IReadOnlyList<Guid> Delegates,
    bool HasWriteTool,
    bool HasWriteCapability,
    bool CanAskPerson);

/// <summary>Where the read-only walk found a problem.</summary>
/// <param name="VersionId">The version at fault.</param>
/// <param name="Reason">Why it is not read-only.</param>
public sealed record NotReadOnlyFinding(Guid VersionId, NotReadOnlyReason Reason);

/// <summary>The walks over a pin-graph snapshot. All are iterative with a visited set, so they terminate on any data.</summary>
public static class DelegationGraph
{
    /// <summary>Finds the first version at or below <paramref name="startId"/> that is not read-only.</summary>
    /// <param name="nodes">The snapshot, by version id.</param>
    /// <param name="startId">The callee version to check (it is included).</param>
    /// <returns>The finding, or null when the callee and everything it can reach are read-only.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk breadth-first from the start with a visited set (a loop is visited once).
    /// 2. A version missing from the snapshot is reported as Unchecked (fail closed).
    /// 3. Otherwise report a write tool, then a write capability, then anything that can ask a person; else enqueue the unvisited delegates.
    /// </remarks>
    public static NotReadOnlyFinding? FindNotReadOnly(IReadOnlyDictionary<Guid, DelegationGraphNode> nodes, Guid startId)
    {
        var seen = new HashSet<Guid> { startId };
        var queue = new Queue<Guid>();
        queue.Enqueue(startId);
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (!nodes.TryGetValue(id, out var node))
            {
                return new NotReadOnlyFinding(id, NotReadOnlyReason.Unchecked);
            }

            if (node.HasWriteTool)
            {
                return new NotReadOnlyFinding(id, NotReadOnlyReason.WriteTool);
            }

            if (node.HasWriteCapability)
            {
                return new NotReadOnlyFinding(id, NotReadOnlyReason.WriteCapability);
            }

            if (node.CanAskPerson)
            {
                return new NotReadOnlyFinding(id, NotReadOnlyReason.AsksPerson);
            }

            foreach (var next in node.Delegates)
            {
                if (seen.Add(next))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return null;
    }

    /// <summary>True when a loop can be reached from <paramref name="startId"/> along delegate pins.</summary>
    /// <param name="nodes">The snapshot, by version id.</param>
    /// <param name="startId">The version to start from.</param>
    /// <returns>True when a cycle exists below the start (including the start pinning itself through others).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Depth-first with an explicit stack and three colours (unvisited, on the current path, done).
    /// 2. An edge to a version that is on the current path is a cycle.
    /// 3. A version missing from the snapshot has no edges.
    /// </remarks>
    public static bool HasCycle(IReadOnlyDictionary<Guid, DelegationGraphNode> nodes, Guid startId)
    {
        var onPath = new HashSet<Guid>();
        var done = new HashSet<Guid>();
        var stack = new Stack<(Guid Id, int Next)>();
        stack.Push((startId, 0));
        onPath.Add(startId);
        while (stack.Count > 0)
        {
            var (id, next) = stack.Pop();
            var edges = nodes.TryGetValue(id, out var node) ? node.Delegates : Array.Empty<Guid>();
            if (next >= edges.Count)
            {
                onPath.Remove(id);
                done.Add(id);
                continue;
            }

            stack.Push((id, next + 1));
            var target = edges[next];
            if (onPath.Contains(target))
            {
                return true;
            }

            if (!done.Contains(target))
            {
                onPath.Add(target);
                stack.Push((target, 0));
            }
        }

        return false;
    }

    /// <summary>The longest chain of delegates below a version, in levels (a version with no delegates is 0; one delegate is 1).</summary>
    /// <param name="nodes">The snapshot, by version id.</param>
    /// <param name="startId">The lead version.</param>
    /// <returns>The depth, or -1 when the graph below the start holds a cycle (check <see cref="HasCycle"/> first for the code).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse a cyclic graph with -1 (a cycle has no finite depth).
    /// 2. Otherwise compute the longest path with memoised post-order on an explicit stack.
    /// </remarks>
    public static int MaxDepth(IReadOnlyDictionary<Guid, DelegationGraphNode> nodes, Guid startId)
    {
        if (HasCycle(nodes, startId))
        {
            return -1;
        }

        var depth = new Dictionary<Guid, int>();
        var stack = new Stack<(Guid Id, bool Expanded)>();
        stack.Push((startId, false));
        while (stack.Count > 0)
        {
            var (id, expanded) = stack.Pop();
            var edges = nodes.TryGetValue(id, out var node) ? node.Delegates : Array.Empty<Guid>();
            if (!expanded)
            {
                if (depth.ContainsKey(id))
                {
                    continue;
                }

                stack.Push((id, true));
                foreach (var edge in edges)
                {
                    if (!depth.ContainsKey(edge))
                    {
                        stack.Push((edge, false));
                    }
                }

                continue;
            }

            depth[id] = edges.Count == 0 ? 0 : edges.Max(e => depth.TryGetValue(e, out var d) ? d + 1 : 1);
        }

        return depth[startId];
    }
}
