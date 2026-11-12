// File: UsageGroupBy.cs
// The dimensions the usage query can group by. Flags so a caller can combine them, for example
// project and model per day.

namespace AgentPlatform.LlmGateway.Domain.Enums;

/// <summary>Grouping dimensions for the usage report.</summary>
[Flags]
public enum UsageGroupBy
{
    /// <summary>One total row.</summary>
    None = 0,

    /// <summary>Group by project.</summary>
    Project = 1,

    /// <summary>Group by the user the call was attributed to.</summary>
    User = 2,

    /// <summary>Group by provider and model.</summary>
    Model = 4,

    /// <summary>Group by UTC calendar day.</summary>
    Day = 8
}
