// File: ApprovalRule.cs
// build-simple-approvals (owner decision 2026-12-02: "just one person approval"). The ONE pure rule behind every approval and publish in the platform: connection approval, project link
// approval, tool publish, agent publish and workflow promotion all ask it "may this person approve this item?".
//   * The approver must not be a maker of the item (the submitter, requester or version author), while the tenant setting "Require a second person" is on.
//   * When the setting is off, the maker may approve their own item; the answer is then SelfApproved, so the caller can mark the audit record "self-approved".
//   * Nothing else is judged here: whether an item needs a second person at all (a read-only tool with no login needs none), the contributor list and the authorship of pinned tools are NOT
//     part of the rule any more (the contributor exclusion and the "authored a pinned tool" rule were removed).
// The SQL triggers repeat the same rule against the same setting (migration 0085).

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>The three possible answers of the approval rule.</summary>
public enum ApprovalVerdict
{
    /// <summary>The approver is not a maker of the item: the normal case.</summary>
    Allowed = 0,

    /// <summary>The approver is a maker of the item and the tenant does not require a second person: allowed, and the audit record is marked self-approved.</summary>
    SelfApproved = 1,

    /// <summary>The approver is a maker of the item and the tenant requires a second person: refused.</summary>
    Refused = 2,
}

/// <summary>The pure "may this person approve this item" rule.</summary>
public static class ApprovalRule
{
    /// <summary>The fixed audit marker recorded (as the "selfApproved" flag attribute) on a record of an approval the maker gave to their own item.</summary>
    public const string SelfApprovedAttribute = "selfApproved";

    /// <summary>Decides whether an approver may approve an item.</summary>
    /// <param name="approverId">The person approving, publishing or promoting.</param>
    /// <param name="makerIds">The makers of the item (submitter, requester, version author); empty when the item has none.</param>
    /// <param name="requireSecondPerson">The tenant setting "Require a second person".</param>
    /// <returns>Allowed when the approver is no maker; otherwise SelfApproved when a second person is not required, else Refused.</returns>
    /// <remarks>
    /// Steps:
    /// 1. If the approver is not among the makers, the verdict is Allowed whatever the setting.
    /// 2. Otherwise the setting decides: off is SelfApproved, on is Refused.
    /// </remarks>
    public static ApprovalVerdict Evaluate(Guid approverId, IEnumerable<Guid> makerIds, bool requireSecondPerson)
    {
        if (!makerIds.Contains(approverId))
        {
            return ApprovalVerdict.Allowed;
        }

        return requireSecondPerson ? ApprovalVerdict.Refused : ApprovalVerdict.SelfApproved;
    }

    /// <summary>Decides whether an approver may approve an item that has a single maker.</summary>
    /// <param name="approverId">The person approving.</param>
    /// <param name="makerId">The one maker.</param>
    /// <param name="requireSecondPerson">The tenant setting.</param>
    /// <returns>The verdict, as <see cref="Evaluate(Guid, IEnumerable{Guid}, bool)"/>.</returns>
    public static ApprovalVerdict Evaluate(Guid approverId, Guid makerId, bool requireSecondPerson) =>
        Evaluate(approverId, new[] { makerId }, requireSecondPerson);
}

/// <summary>
/// Remembers, for ONE request (a scoped service), that an approval the caller gave was a self-approval, so the host can mark the request's audit record. Holds a flag only: no I/O, no identity.
/// </summary>
public sealed class SelfApprovalNote
{
    private int _marked;

    /// <summary>Gets a value indicating whether a self-approval was allowed during this request.</summary>
    public bool IsSelfApproved => Volatile.Read(ref _marked) == 1;

    /// <summary>Marks the request as holding a self-approval.</summary>
    public void Mark() => Interlocked.Exchange(ref _marked, 1);
}
