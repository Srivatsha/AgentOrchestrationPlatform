// File: ApprovalListFilter.cs
// The optional narrowing the approval lists and their counts share (approval summary cards, owner 2026-11-29): one project, an SLA window
// for pending tasks, and a "decided since" instant for the completed list. The SAME filter feeds the list query and the count query,
// so a card's number always equals what its filtered list shows. A null filter (or all-default members) changes nothing.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>Which pending tasks the SLA filter keeps.</summary>
public enum ApprovalSlaFilter
{
    /// <summary>No SLA narrowing.</summary>
    None = 0,

    /// <summary>Pending tasks whose SLA deadline has passed.</summary>
    Overdue = 1,

    /// <summary>Pending tasks still within SLA whose deadline falls in the next 24 hours.</summary>
    DueSoon = 2,
}

/// <summary>Optional narrowing of an approval list or count.</summary>
/// <param name="ProjectId">Keep only tasks whose workflow belongs to this project (the caller's project scope still applies; an unreachable project yields nothing).</param>
/// <param name="Sla">SLA window for pending lists (ignored for the completed list).</param>
/// <param name="DecidedSince">For the completed list: keep only tasks decided (Resolved) at or after this UTC instant; cancelled tasks are left out.</param>
public sealed record ApprovalListFilter(Guid? ProjectId = null, ApprovalSlaFilter Sla = ApprovalSlaFilter.None, DateTime? DecidedSince = null);

/// <summary>How many tasks were decided in a window and how long they took on average from request to decision.</summary>
/// <param name="Count">Tasks decided.</param>
/// <param name="AverageSeconds">Mean seconds from creation to decision, or null when there are none.</param>
public sealed record ApprovalDecisionStats(int Count, double? AverageSeconds);
