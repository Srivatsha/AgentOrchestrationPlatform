// File: ProjectLinkRules.cs
// The pure rules of project connection links (build-project-connections A3; brief D1, D2, D6, D9 SE-P01 and SE-P10). No I/O, no clock, no secret:
//   * the closed vocabularies (data scope, status, change kind, origin) shared with the SQL CHECK constraints of migration 0069;
//   * the change kind of a change request (login, data or both);
//   * pair PROVENANCE (SE-P01): which pairs a project's link may deliver, so a project can never borrow the login another project registered;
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

    /// <summary>
    /// SE-P01 pair provenance: may a link of this project deliver this (target type, scope name) pair through this asset?
    /// </summary>
    /// <param name="isConnectionActivePair">True when the pair equals the connection's own Active revision pair (case a: always allowed; it takes precedence over the cross-project refusal, SE-P16).</param>
    /// <param name="pairRegistered">True when a <c>security.TenantCredentialScopes</c> row of the tenant names the pair.</param>
    /// <param name="registeredProjectId">That row's ProjectId (null for a tenant login); ignored when <paramref name="pairRegistered"/> is false.</param>
    /// <param name="linkProjectId">The link's project (null = workflows outside a project).</param>
    /// <param name="assetProjectId">The Credential asset's project (null = a shared, tenant-level asset).</param>
    /// <returns>True when the pair may be delivered; false means 404 LINK_TARGET_NOT_FOUND.</returns>
    /// <remarks>
    /// Steps:
    /// 1. (a) the connection's own Active pair is always allowed.
    /// 2. (b) a registered pair whose row names the link's own project is allowed (a login added for this project), through any asset.
    /// 3. (c) a registered pair with no project (a tenant login) and (d) a pair in no registry row are allowed only through a shared (tenant-level) asset.
    /// 4. A pair registered to ANOTHER project, or to a project when the link has none, is refused whichever asset names it.
    /// </remarks>
    public static bool IsPairAllowed(bool isConnectionActivePair, bool pairRegistered, Guid? registeredProjectId, Guid? linkProjectId, Guid? assetProjectId)
    {
        if (isConnectionActivePair)
        {
            return true;
        }

        if (!pairRegistered || registeredProjectId is null)
        {
            return assetProjectId is null;
        }

        return linkProjectId is { } project && registeredProjectId == project;
    }
}
