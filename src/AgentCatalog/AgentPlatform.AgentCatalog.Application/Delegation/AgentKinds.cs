// File: AgentKinds.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 section 3). The Kind of an agent version. The LIST of kinds is data (ref.AgentKinds: code, label, available flag); code keeps only
// the runtimes that exist (today Reasoning) and the check that every available row has one, the same pattern as ConnectorOperationRule.HasRuntime. A kind whose row is not available, or has no
// runtime, cannot be saved on a version. Nothing here holds a tenant, a user or a secret.

namespace AgentPlatform.AgentCatalog.Application.Delegation;

/// <summary>One row of ref.AgentKinds.</summary>
/// <param name="KindCode">The stable code (Reasoning, Deterministic, External).</param>
/// <param name="Label">The name shown to people.</param>
/// <param name="Description">What the kind is.</param>
/// <param name="IsAvailable">True when agents of this kind may be built now.</param>
/// <param name="SortOrder">Display order.</param>
/// <param name="ShortLabel">The chip label used in lists, filters and the run page (ref.AgentKinds.ShortLabel, migration 0087); empty only for a row from before 0087.</param>
public sealed record AgentKindInfo(string KindCode, string Label, string Description, bool IsAvailable, int SortOrder, string ShortLabel = "");

/// <summary>Reads the agent kinds from ref.AgentKinds.</summary>
public interface IAgentKindReader
{
    /// <summary>Lists every kind in display order, available or not.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The rows; a failed read throws, so callers fail closed.</returns>
    Task<IReadOnlyList<AgentKindInfo>> ListAsync(CancellationToken cancellationToken);
}

/// <summary>The kind constants that code needs and the runtime registry.</summary>
public static class AgentKinds
{
    /// <summary>The only kind with a runtime today: a language-model agent.</summary>
    public const string Reasoning = "Reasoning";

    /// <summary>The code of the refusal for a kind that is not in ref.AgentKinds.</summary>
    public const string UnknownCode = "AGENT_KIND_UNKNOWN";

    /// <summary>The code of the refusal for a kind that is listed but not available (or has no runtime).</summary>
    public const string NotAvailableCode = "AGENT_KIND_NOT_AVAILABLE";

    /// <summary>The kinds that have a run-time implementation in this build. The kind list itself stays data; this is only "what can execute".</summary>
    private static readonly IReadOnlySet<string> Runtimes = new HashSet<string>(StringComparer.Ordinal) { Reasoning };

    /// <summary>The kind codes that have a runtime.</summary>
    public static IReadOnlyCollection<string> KindsWithRuntime => Runtimes.ToArray();

    /// <summary>True when the kind has a run-time implementation.</summary>
    /// <param name="kindCode">The code (ordinal).</param>
    /// <returns>True when a runtime exists.</returns>
    public static bool HasRuntime(string? kindCode) => kindCode is not null && Runtimes.Contains(kindCode);

    /// <summary>Lists the available kinds that have no runtime: the startup and test check (must be empty).</summary>
    /// <param name="kinds">The rows of ref.AgentKinds.</param>
    /// <returns>The codes of available rows without a runtime.</returns>
    public static IReadOnlyList<string> AvailableWithoutRuntime(IEnumerable<AgentKindInfo> kinds) =>
        kinds.Where(k => k.IsAvailable && !HasRuntime(k.KindCode)).Select(k => k.KindCode).ToArray();

    /// <summary>Decides whether a kind may be saved on a version.</summary>
    /// <param name="kinds">The rows of ref.AgentKinds.</param>
    /// <param name="kindCode">The requested kind.</param>
    /// <returns>Null when acceptable; otherwise the stable refusal code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A code not in the table is AGENT_KIND_UNKNOWN (exact, case-sensitive match).
    /// 2. A row that is not available, or has no runtime, is AGENT_KIND_NOT_AVAILABLE.
    /// </remarks>
    public static string? RefusalFor(IEnumerable<AgentKindInfo> kinds, string kindCode)
    {
        var row = kinds.FirstOrDefault(k => string.Equals(k.KindCode, kindCode, StringComparison.Ordinal));
        if (row is null)
        {
            return UnknownCode;
        }

        return row.IsAvailable && HasRuntime(row.KindCode) ? null : NotAvailableCode;
    }
}
