// File: LinkLoginRule.cs
// build-project-connections-b, slice L3 (owner-requested revision 2026-11-27: a project link's login must meet the same read-only rule as the connection's own login). The PURE pieces of the
// link side of that rule, so the link revision view and the approval transaction cannot drift apart (no database, no I/O, no secrets):
//   * RequiresReadOnlyEvidence   which approvals need a read-only check of the link's login: a Relational connection whose resulting scope can use queries (all data, or a Selected list that
//                                names an approvedQuery key of the latest Published version) and whose revision carries a login pair;
//   * Blocks                     which verdicts refuse such an approval (anything but ReadOnly: can write, unchecked and no evidence);
//   * VerdictWord / CannotCheckCode  the wire words of the view.
// The verdict itself comes from LoginWriteRights.Judge in RelationalEngine.Domain (the same function the Runner's run-time gate uses). Evidence is bound to (the revision's frozen pair + the
// connection's ACTIVE destination) by the TestedTargetSha256 digest, so a login swap or a destination change invalidates it. Nothing here names a pair, a username or a vault path.

using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.ProjectLinks;

/// <summary>The link-login read-only rule as pure functions and fixed texts.</summary>
public static class LinkLoginRule
{
    /// <summary>The refusal code of an approval whose login can change data or was never checked.</summary>
    public const string RefusalCode = RelationalErrorCodes.WritableLoginNotAllowed;

    /// <summary>The fixed sentence the approver reads (the owner's wording, 2026-11-27).</summary>
    public const string RefusalMessage = "This project's login can change data. Ask your DBA for a read-only login, then check the login again.";

    /// <summary>The reason the approval re-check hands the store to say "refuse with <see cref="RefusalCode"/>" (any other reason is LINK_CHANGED).</summary>
    public const string RecheckReason = "writable login";

    /// <summary>The hourly limit of link login checks per user.</summary>
    public const int PerUserPerHour = 20;

    /// <summary>The hourly limit of link login checks per tenant.</summary>
    public const int PerTenantPerHour = 100;

    /// <summary>The 429 code of the hourly limits.</summary>
    public const string HourlyLimitCode = "LINK_LOGIN_CHECK_RATE_LIMITED";

    /// <summary>The 429 code of the per-minute limits (the same one the Test and query-test requests use).</summary>
    public const string MinuteLimitCode = "TEST_RATE_LIMITED";

    /// <summary>The 409 code of a revision that cannot be checked (not open, link removed, no pair, or the connection has no login of its own).</summary>
    public const string NotAvailableCode = RelationalErrorCodes.LinkLoginNotAvailable;

    /// <summary>The 409 code of an open job on the connection.</summary>
    public const string JobOpenCode = "JOB_OPEN";

    /// <summary>The ConnectionOperation kind of an approvedQuery (see LinkOperationReader).</summary>
    private const string QueryKind = "Query";

    /// <summary>Tells whether a connection type key is a Relational (SQL Server) connection.</summary>
    /// <param name="typeKey">The connection's type key (sql-server, or relational for another provider).</param>
    /// <returns>True for a Relational connection.</returns>
    public static bool IsRelational(string? typeKey) => typeKey is "sql-server" or "relational";

    /// <summary>Tells whether approving a revision needs read-only evidence for its login.</summary>
    /// <param name="typeKey">The connection's type key.</param>
    /// <param name="hasLoginPair">True when the revision carries a login pair (a revision with none has nothing to check).</param>
    /// <param name="dataScope">The revision's data scope, All or Selected.</param>
    /// <param name="selectedKeys">The revision's Selected operation keys.</param>
    /// <param name="operations">The connection's operations (latest Published version).</param>
    /// <returns>True when the connection is Relational, the revision has a pair and the scope can use queries.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Not Relational, or no pair on the revision: no evidence needed.
    /// 2. All data: queries are in scope, evidence needed.
    /// 3. Selected: needed only when a chosen key is an approvedQuery of the connection's operations (a Selected list of tables and views only never runs a query).
    /// </remarks>
    public static bool RequiresReadOnlyEvidence(string? typeKey, bool hasLoginPair, string dataScope, IReadOnlyList<string> selectedKeys, IReadOnlyList<ConnectionOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(selectedKeys);
        ArgumentNullException.ThrowIfNull(operations);
        if (!IsRelational(typeKey) || !hasLoginPair)
        {
            return false;
        }

        if (!string.Equals(dataScope, ProjectLinkRules.DataScopeSelected, StringComparison.Ordinal))
        {
            return true;
        }

        var queries = operations.Where(o => string.Equals(o.Kind, QueryKind, StringComparison.Ordinal)).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        return selectedKeys.Any(queries.Contains);
    }

    /// <summary>Tells whether a verdict refuses an approval that needs evidence.</summary>
    /// <param name="verdict">The verdict.</param>
    /// <returns>True unless the verdict is ReadOnly.</returns>
    public static bool Blocks(LoginRightsVerdict verdict) => verdict != LoginRightsVerdict.ReadOnly;

    /// <summary>The wire word of a verdict.</summary>
    /// <param name="verdict">The verdict.</param>
    /// <returns>readOnly, canWrite, unchecked or notChecked.</returns>
    public static string VerdictWord(LoginRightsVerdict verdict) => verdict switch
    {
        LoginRightsVerdict.ReadOnly => "readOnly",
        LoginRightsVerdict.CanWrite => "canWrite",
        LoginRightsVerdict.Unchecked => "unchecked",
        _ => "notChecked",
    };

    /// <summary>The fixed plain text of a refusal or cannot-check code.</summary>
    /// <param name="code">A code of this slice.</param>
    /// <returns>The text (safe to show).</returns>
    public static string MessageFor(string code) => code switch
    {
        "CONNECTION_NOT_ACTIVE" => "This connection is not approved yet, so a project login cannot be checked.",
        "CONNECTION_ARCHIVED" => "The connection is archived.",
        "NOT_RELATIONAL" => "This connection is not a SQL Server connection.",
        NotAvailableCode => "This login cannot be checked: the request is no longer open, the link was removed, or the connection has no login of its own to check with.",
        JobOpenCode => "A test or check of this connection is already running. Wait for it to finish.",
        MinuteLimitCode => "Too many tests were requested a moment ago. Wait a minute and try again.",
        HourlyLimitCode => "Too many login checks were requested in the last hour. Try again later.",
        "NO_DETAILS" => "This connection's details are not saved, so a project login cannot be checked.",
        _ => "The login could not be checked.",
    };
}
