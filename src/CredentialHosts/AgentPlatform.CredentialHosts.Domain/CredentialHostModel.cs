// File: CredentialHostModel.cs
// The consumer contract of "a credential goes only to the destination of the connection a second person approved" (owner decision 2026-11-20; build-destination-simplification;
// supersedes the per-scope allowed-hosts design of build-connection-wizard deliverable 7 and threat model connection-wizard.md section 5.2).
//
// There is NO list of hosts any more. The destination a credential may reach is read from the connection REVISION the credential is leased for (its relational details, its mailbox
// details, or its base URL), never from a request. This file holds the types every consumer shares:
//   * CredentialHost                           a NORMALISED destination; built only by CredentialHostNormalizer (internal constructor), so a consumer cannot compare un-normalised text.
//   * CredentialHostQuery / CredentialHostDecision / ICredentialHostPolicy   the question and the answer: may the credential for this revision be sent to this destination now?
//   * RevisionBinding / ScopeClaim             what the server read about the revision (status, own destination, open submission time, and two separate sets for the scope: the
//                                              CURRENT approved destinations, archived connections included, and other revisions' open claims; SE-D01/SE-D02/SE-D09/SE-D10).
//   * ICredentialScopeBindingReader            "is this scope used by any connection revision?", for a run lease that names no connection (design decision D2).
// Pure data and contracts: no I/O, no references, no third-party library.

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>The state of the revision (or equivalent object) whose credential is being decided.</summary>
public enum CredentialRevisionState
{
    /// <summary>A Draft: not yet approved by a second person. A Draft receives a credential only after submission, only for its own destination, and only when that destination is a current approved destination of the scope, or (before the scope's first approval) the destination of the earliest open claim (D1, SE-D01, SE-D02, SE-D09, SE-D10).</summary>
    Draft = 0,

    /// <summary>Active: approved by a second person. It receives the credential for its own destination only.</summary>
    Active = 1,
}

/// <summary>Why the credential is wanted (audit; and the unreferenced-scope rule of a run lease differs by purpose).</summary>
public enum CredentialHostPurpose
{
    /// <summary>A "Test connection" reachability probe by the Runner (kind Reachability).</summary>
    ConnectionTest = 0,

    /// <summary>The wizard's sample request.</summary>
    SampleRequest = 1,

    /// <summary>A database introspection job.</summary>
    Introspection = 2,

    /// <summary>A real call of a run.</summary>
    RunCall = 3,

    /// <summary>The browser engine typing a secret into a page.</summary>
    BrowserSecureText = 4,

    /// <summary>The wizard's credentialed test request (kind TestRequest: a GET or HEAD of a path under the base URL).</summary>
    TestRequest = 5,

    /// <summary>Email intake: a poll cycle or a mailbox Test/Discover job.</summary>
    MailboxIntake = 6,

    /// <summary>SE-B02: a relational query test (maker-written SELECT text, rows returned). Deliberately NOT a probe purpose: it never unlocks the unsubmitted-Draft Option 2 and is only ever leased for an Active revision.</summary>
    QueryTest = 7,

    /// <summary>build-project-connections-b L2: a write-rights check of a project link revision's own login against the connection's Active destination (no data read). Deliberately NOT a probe purpose (never unlocks the unsubmitted-Draft Option 2) and only ever leased for an Active connection revision; the link-revision authorization is decided by the Broker before the host rule.</summary>
    LinkLoginCheck = 8,

    /// <summary>build-send-email-step: one email sent by a run through a mailbox connection's SMTP destination. Decided only for an ACTIVE revision whose "can send email" details a second person approved, and only at that revision's SMTP host and port (never the IMAP one, never a Draft).</summary>
    MailboxSend = 9,
}

/// <summary>The outcome class of a decision.</summary>
public enum CredentialHostOutcome
{
    /// <summary>Do not deliver the credential.</summary>
    Refuse = 0,

    /// <summary>The destination is the revision's own approved (or, for a submitted Draft, own proposed) destination: deliver.</summary>
    Allow = 1,
}

/// <summary>The specific reason of a refusal. Every code is stable and is audited.</summary>
public enum CredentialHostRefusal
{
    /// <summary>Not a refusal.</summary>
    None = 0,

    /// <summary>The destination could not be normalised (or was missing).</summary>
    HostInvalid = 1,

    /// <summary>The target type or scope name is malformed, or is not the revision's own credential pair.</summary>
    ScopeInvalid = 2,

    /// <summary>A Draft that has no open submission (or whose submission was superseded by a later save): the credential is not delivered before the revision was put to a second person.</summary>
    NotSubmitted = 3,

    /// <summary>The destination is not the destination of the revision the credential is leased for.</summary>
    DestinationMismatch = 4,

    /// <summary>A Draft names a destination that is not a current approved destination of the scope (once the scope was ever approved), or not the earliest open claim's destination (before its first approval): an approved credential never goes to a new or retired destination before a second person approves it.</summary>
    ScopeBoundElsewhere = 5,

    /// <summary>A fixed protection refused the destination (metadata or link-local address, loopback outside Development, the platform's own endpoint). Decided by the engines, carried here so the code is audited uniformly.</summary>
    FixedProtection = 6,

    /// <summary>The request names no connection and the credential kind (relational, mailbox, browser secure text) or the scope (used by a connection revision) requires one.</summary>
    ConnectionRequired = 7,

    /// <summary>The revision is unknown to the tenant, archived, Superseded or Discarded: nothing approved binds a credential to it.</summary>
    RevisionNotUsable = 8,

    /// <summary>The binding could not be read: fail closed.</summary>
    Unavailable = 9,

    /// <summary>build-send-email-step: the revision has no approved SMTP send details (the connection cannot send email).</summary>
    SendNotApproved = 10,
}

/// <summary>The operation keys of a mailbox connection that a project link and the Broker know by name.</summary>
public static class MailboxOperationKeys
{
    /// <summary>Sending one email (build-send-email-step). A link allows it only with its separate Send permission; the Broker issues a login for it only at the approved SMTP destination.</summary>
    public const string Send = "email.send";
}

/// <summary>Whether a credential scope is used by any connection revision of the tenant (D2).</summary>
public enum CredentialScopeBindingState
{
    /// <summary>No connection revision references the scope: a run lease with no connection id keeps today's unbound behaviour (a plain credential asset read).</summary>
    Unbound = 0,

    /// <summary>At least one connection revision references the scope: a lease must name its connection.</summary>
    Bound = 1,

    /// <summary>The state could not be read: callers fail closed.</summary>
    Unavailable = 2,
}

/// <summary>A normalised destination: the lower-case A-label host name or canonical IP text, and an explicit port. Built only by <see cref="CredentialHostNormalizer"/>.</summary>
public sealed record CredentialHost
{
    /// <summary>Creates a host (internal: only the normaliser produces one).</summary>
    /// <param name="name">The normalised host name or canonical IP text (no brackets).</param>
    /// <param name="port">The explicit port.</param>
    /// <param name="isIpLiteral">True when <paramref name="name"/> is an IP literal.</param>
    internal CredentialHost(string name, int port, bool isIpLiteral)
    {
        Name = name;
        Port = port;
        IsIpLiteral = isIpLiteral;
    }

    /// <summary>The normalised host name (lower-case A-labels) or the canonical IP text (compressed lower-case IPv6, IPv4-mapped IPv6 as IPv4).</summary>
    public string Name { get; }

    /// <summary>The explicit port (scheme or target-type defaults are filled in by the normaliser).</summary>
    public int Port { get; }

    /// <summary>True when <see cref="Name"/> is an IP literal.</summary>
    public bool IsIpLiteral { get; }

    /// <summary>A display form safe for logs and the Console: <c>host:port</c> (IPv6 in brackets).</summary>
    public string Display => IsIpLiteral && Name.Contains(':') ? "[" + Name + "]:" + Port : Name + ":" + Port;

    /// <summary>True when both destinations have the same normalised name and port (the one comparison every binding decision uses).</summary>
    /// <param name="other">The other destination.</param>
    /// <returns>True when equal.</returns>
    public bool SameDestination(CredentialHost? other) => other is not null && Port == other.Port && string.Equals(Name, other.Name, StringComparison.Ordinal);
}

/// <summary>The question: may the credential of this revision be sent to this destination now?</summary>
/// <param name="TenantId">The tenant (from a validated token or claims, never a request body).</param>
/// <param name="TargetType">The credential target type (<c>HttpApi</c>, <c>Relational</c>, <c>Mailbox</c>, ...).</param>
/// <param name="ScopeName">The credential scope name.</param>
/// <param name="Host">The normalised destination the credential is for.</param>
/// <param name="RevisionState">Draft or Active, as the caller understands it; the decision uses the state READ from the revision row.</param>
/// <param name="Purpose">Why the credential is wanted.</param>
/// <param name="RevisionId">The connection revision the credential is for. Null is refused (ConnectionRequired): a credential is never decided without the revision it is bound to.</param>
public sealed record CredentialHostQuery(
    Guid TenantId, string TargetType, string ScopeName, CredentialHost Host, CredentialRevisionState RevisionState, CredentialHostPurpose Purpose, Guid? RevisionId = null);

/// <summary>What the server read about one revision (never supplied by a request).</summary>
/// <param name="Status">The revision status: Draft, Active, Superseded or Discarded.</param>
/// <param name="TargetType">The revision's credential target type, or null when it carries no credential.</param>
/// <param name="ScopeName">The revision's credential scope name, or null.</param>
/// <param name="Destination">The revision's own normalised destination (relational server and port, mailbox server and port, or base URL), or null when it could not be normalised.</param>
/// <param name="OpenSubmittedAt">
/// When the revision's Pending submission was made, or null when it has none. Any later save of the revision, its details or its owned definition draft supersedes the submission
/// (triggers of migration 0054), so a Pending submission always describes the current content.
/// </param>
/// <param name="ScopeEverApproved">True when any revision of the tenant on the same target type and scope was ever approved by a second person (Status Active or Superseded, any connection, archived included).</param>
/// <param name="Approved">
/// The scope's CURRENT approved destinations (null for an unnormalisable one): the destination of each connection's Active revision on the same target type and scope, archived
/// connections included (archiving leaves the Active revision and ActiveRevisionId in place). Superseded revisions are NOT here (SE-D10: a retired destination never comes back
/// without a second person). Never merged with <paramref name="Claims"/>.
/// </param>
/// <param name="SendDestination">build-send-email-step: the revision's approved SMTP host and port, or null when the revision has no send details (or they do not normalise: never matches).</param>
/// <param name="Claims">The destinations and submission times of OTHER revisions' Pending submissions on the same target type and scope (withdrawn, superseded or discarded ones never appear).</param>
public sealed record RevisionBinding(
    string Status, string? TargetType, string? ScopeName, CredentialHost? Destination, DateTime? OpenSubmittedAt, bool ScopeEverApproved,
    IReadOnlyList<CredentialHost?> Approved, IReadOnlyList<ScopeClaim> Claims, CredentialHost? SendDestination = null)
{
    /// <summary>True when the revision has a Pending submission.</summary>
    public bool HasOpenSubmission => OpenSubmittedAt is not null;
}

/// <summary>Another revision's open (Pending) submission on the same credential pair: its destination and when it was submitted.</summary>
/// <param name="Destination">The claimed destination, or null when it could not be normalised (never matches).</param>
/// <param name="SubmittedAt">When the Pending submission was made (UTC).</param>
public sealed record ScopeClaim(CredentialHost? Destination, DateTime SubmittedAt);

/// <summary>The answer. Deliver the credential only when <see cref="MayDeliver"/> is true.</summary>
/// <param name="Outcome">Allow or Refuse.</param>
/// <param name="Refusal">The refusal reason (None unless Refuse).</param>
/// <param name="ViaApprovedDestination">True only for an Allow of a Draft revision for a Test or Discover purpose at a destination the scope is already approved for (no submission needed).</param>
/// <param name="RevisionSubmitted">For an ApprovedDestination Allow only: whether the Draft had an open submission when the decision was made (audited as <c>submitted</c>); null otherwise.</param>
public sealed record CredentialHostDecision(CredentialHostOutcome Outcome, CredentialHostRefusal Refusal, bool ViaApprovedDestination = false, bool? RevisionSubmitted = null)
{
    /// <summary>True when the credential may be delivered.</summary>
    public bool MayDeliver => Outcome == CredentialHostOutcome.Allow;

    /// <summary>Stable audit reason code (the refusal's name); null when not refused.</summary>
    public string? ReasonCode => Refusal == CredentialHostRefusal.None ? null : Refusal.ToString();

    /// <summary>The audit <c>hostPolicy</c> attribute: <c>Bound</c> (delivered to the connection's own destination), <c>ApprovedDestination</c> (a Draft Test or Discover at an already approved destination) or <c>Refused</c>.</summary>
    public string HostPolicy => !MayDeliver ? "Refused" : ViaApprovedDestination ? "ApprovedDestination" : "Bound";

    /// <summary>Builds a refusal.</summary>
    /// <param name="refusal">The reason (must not be None).</param>
    /// <returns>The decision.</returns>
    public static CredentialHostDecision Refuse(CredentialHostRefusal refusal) => new(CredentialHostOutcome.Refuse, refusal);

    /// <summary>The Allow decision.</summary>
    public static CredentialHostDecision Allowed { get; } = new(CredentialHostOutcome.Allow, CredentialHostRefusal.None);

    /// <summary>The Allow of a Draft Test or Discover at a destination its scope is already approved for (Option 2 of the setup chunk); audited as ApprovedDestination.</summary>
    public static CredentialHostDecision AllowedApprovedDestination { get; } = new(CredentialHostOutcome.Allow, CredentialHostRefusal.None, ViaApprovedDestination: true);

    /// <summary>The ApprovedDestination Allow carrying whether the Draft was submitted, so the audit can say <c>submitted</c> truthfully.</summary>
    /// <param name="submitted">True when the Draft had an open submission.</param>
    /// <returns>The decision.</returns>
    public static CredentialHostDecision ApprovedDestinationFor(bool submitted) => new(CredentialHostOutcome.Allow, CredentialHostRefusal.None, ViaApprovedDestination: true, RevisionSubmitted: submitted);
}

/// <summary>
/// The one reusable decision service. Implemented by CredentialHosts.Application (<c>CredentialHostPolicy</c>) over a SQL reader of the revision row; consumed by the Broker, the Runner,
/// the connection test worker, the wizard services and the browser engine.
/// </summary>
public interface ICredentialHostPolicy
{
    /// <summary>Decides whether the credential of (tenant, revision) may be sent to the destination. Never throws for a decision; fails closed.</summary>
    /// <param name="query">The question.</param>
    /// <param name="cancellationToken">Cancellation (a cancelled call throws OperationCanceledException; any other failure is an Unavailable refusal).</param>
    /// <returns>The decision.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A missing destination, a malformed target type or scope name, or no revision id is refused without reading anything.
    /// 2. Read the revision's binding (no cache). A read failure is Unavailable (fail closed).
    /// 3. Apply <see cref="CredentialHostRules.Decide"/> (the binding rule).
    /// </remarks>
    Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken);
}

/// <summary>Answers "is this credential scope used by any connection revision?" for a caller that has no connection (a run lease that names none).</summary>
public interface ICredentialScopeBindingReader
{
    /// <summary>Reads whether the scope is referenced. Never throws for a read failure: it returns Unavailable (callers fail closed).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Bound (a revision of any status references it), Unbound or Unavailable.</returns>
    Task<CredentialScopeBindingState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);
}
