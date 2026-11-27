// File: ProjectLinkRules.cs
// The pure rules of project connection links (build-project-connections A3; brief D1, D2, D6, D9 SE-P01 and SE-P10). No I/O, no clock, no secret:
//   * the closed vocabularies (data scope, status, change kind, origin) shared with the SQL CHECK constraints of migration 0069;
//   * the change kind of a change request (login, data or both);
//   * pair PROVENANCE (SE-P01) lives in ONE place, CredentialHosts.Domain LinkPairProvenanceRule (shared with the Credential Broker; SE-A01), not here;
//   * the decision comment check (0 to 1,000 characters, no NUL);
//   * operation key checks (a Selected link needs 1 to MaxOperations distinct keys of at most 200 characters, each an operation of the connection).
// The same rules run at request, at change, at approval (re-checked inside the approval transaction) and, for provenance, in the Credential Broker with a fresh read.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Closed vocabularies and pure rules of project connection links.</summary>
public static class ProjectLinkRules
{
    /// <summary>Data scope: every operation the connection offers (and, in part B, everything it will offer in future versions of the same definition).</summary>
    public const string DataScopeAll = "All";

    /// <summary>Data scope: only the listed operation keys; an operation added later is NOT granted.</summary>
    public const string DataScopeSelected = "Selected";

    /// <summary>Revision status: waiting for a second person.</summary>
    public const string StatusPending = "Pending";

    /// <summary>Revision status: the one runs use.</summary>
    public const string StatusApproved = "Approved";

    /// <summary>Revision status: replaced by a later approved revision.</summary>
    public const string StatusSuperseded = "Superseded";

    /// <summary>Revision status: refused by the approver.</summary>
    public const string StatusRejected = "Rejected";

    /// <summary>Revision status: taken back by its requester (or a tenant Admin), or by removal of the link.</summary>
    public const string StatusWithdrawn = "Withdrawn";

    /// <summary>Change kind: the first revision of a link.</summary>
    public const string ChangeCreate = "Create";

    /// <summary>Change kind: only the login changes.</summary>
    public const string ChangeLogin = "ChangeLogin";

    /// <summary>Change kind: only the data scope changes.</summary>
    public const string ChangeData = "ChangeData";

    /// <summary>Change kind: both change.</summary>
    public const string ChangeLoginAndData = "ChangeLoginAndData";

    /// <summary>Change kind: written only by migration 0070 (never by this service).</summary>
    public const string ChangeCarriedOver = "CarriedOver";

    /// <summary>The origin of a link requested through the service.</summary>
    public const string OriginRequested = "Requested";

    /// <summary>The origin of a link created by migration 0070.</summary>
    public const string OriginCarriedOver = "CarriedOver";

    /// <summary>The longest decision comment.</summary>
    public const int MaxCommentLength = 1000;

    /// <summary>The longest operation key (the width of the column).</summary>
    public const int MaxOperationKeyLength = 200;

    /// <summary>The most operation keys one Selected revision may list (a defensive bound; a connection offers far fewer).</summary>
    public const int MaxOperations = 500;

    /// <summary>Requests and changes allowed per user per window (in memory, per process).</summary>
    public const int RateLimitPerWindow = 20;

    /// <summary>The rate-limit window.</summary>
    public static readonly TimeSpan RateLimitWindow = TimeSpan.FromMinutes(10);

    /// <summary>Tells whether a data scope text is one of the two values.</summary>
    /// <param name="scope">The text.</param>
    /// <returns>True for All and Selected (exact, case-insensitive input is normalised by <see cref="NormalizeDataScope"/>).</returns>
    public static bool IsDataScope(string? scope) => scope is DataScopeAll or DataScopeSelected;

    /// <summary>Maps the wire value (all or selected, any case) to the stored value.</summary>
    /// <param name="wire">The request text.</param>
    /// <returns>All or Selected, or null when the text is neither.</returns>
    public static string? NormalizeDataScope(string? wire) => wire?.Trim().ToLowerInvariant() switch
    {
        "all" => DataScopeAll,
        "selected" => DataScopeSelected,
        _ => null,
    };

    /// <summary>The change kind of a change request.</summary>
    /// <param name="loginChanged">The asset (hence the pair) differs from the approved revision's.</param>
    /// <param name="dataChanged">The data scope or the operation list differs.</param>
    /// <returns>ChangeLogin, ChangeData or ChangeLoginAndData; null when nothing differs (400 NO_CHANGE).</returns>
    public static string? ChangeKindFor(bool loginChanged, bool dataChanged) =>
        loginChanged ? (dataChanged ? ChangeLoginAndData : ChangeLogin) : (dataChanged ? ChangeData : null);

    /// <summary>Tells whether a decision comment is acceptable: absent, or at most 1,000 characters with no NUL.</summary>
    /// <param name="comment">The comment.</param>
    /// <returns>True when acceptable.</returns>
    public static bool IsValidComment(string? comment) =>
        comment is null || (comment.Length <= MaxCommentLength && !comment.Contains('\0'));

    /// <summary>Normalises an operation key list: trims nothing, keeps case (keys are stored, never names), removes exact duplicates.</summary>
    /// <param name="keys">The keys from the request.</param>
    /// <returns>The distinct keys in first-seen order, or null when any key is blank, too long or holds a control character, or the list exceeds <see cref="MaxOperations"/>.</returns>
    public static IReadOnlyList<string>? NormalizeKeys(IEnumerable<string?>? keys)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys ?? Array.Empty<string?>())
        {
            if (string.IsNullOrEmpty(key) || key.Length > MaxOperationKeyLength || key.Any(char.IsControl))
            {
                return null;
            }

            if (seen.Add(key))
            {
                list.Add(key);
            }
        }

        return list.Count > MaxOperations ? null : list;
    }
}
