// File: CredentialDenyReason.cs
// The specific, structured reason behind a Deny decision - one value per check
// IPolicyEvaluator.EvaluateAsync performs, in the order component-technical-specification.md
// §11 lists them. Kept as a structured enum (in addition to the free-form reason string the
// spec's PolicyDecision carries) precisely so the "tested against fixtures for every Deny
// reason" item in §11's Testing checklist can assert on a specific reason rather than
// pattern-matching prose.

namespace AgentPlatform.CredentialBroker.Domain.Enums;

/// <summary>Why a policy evaluation produced <see cref="PolicyDecisionResult.Deny"/>.</summary>
public enum CredentialDenyReason
{
    /// <summary>Not a deny - only meaningful alongside <see cref="PolicyDecisionResult.Allow"/>.</summary>
    None,

    /// <summary>
    /// No <c>execution.RunHistory</c> row exists for the requested RunId at all. Kept distinct
    /// from <see cref="RunNotActive"/> because <c>security.CredentialAuditLog.RunId</c> is a
    /// real, enforced <c>FOREIGN KEY REFERENCES execution.RunHistory(RunId)</c> - there is no
    /// row this reason could reference, so a Deny for this reason cannot be written into that
    /// table at all (see CredentialBrokerService.cs's RequestAsync for the one deliberate
    /// exception to "every denial gets an audit row," and why it's safe).
    /// </summary>
    RunNotFound,

    /// <summary>A real run exists but is not in a Running status (e.g. Completed, Cancelled).</summary>
    RunNotActive,

    /// <summary>The run's workflow version never declared this credential scope at authoring time.</summary>
    ScopeNotAuthorized,

    /// <summary>The tenant has reached (or exceeded) its MaxCredentialLeasesPerHour quota.</summary>
    QuotaExceeded,

    /// <summary>
    /// The run exists but belongs to a different tenant than the one the caller's validated service token names. A real run row exists, so this
    /// denial IS audited (unlike <see cref="RunNotFound"/>); the caller-facing text is identical to RunNotFound so it is no oracle for run existence.
    /// </summary>
    TenantMismatch,

    /// <summary>
    /// A probe lease request (build-connector-credentials part 3) named a connection test that is unknown, belongs to another tenant, is not in the claimed
    /// (Running) state, is on a revision that is not Active, or has no credential scope. ONE reason for all of them, so the answer is no oracle.
    /// </summary>
    ProbeNotAvailable,

    /// <summary>An unrevoked probe lease already exists for this connection test (a re-request is allowed only after the first was revoked).</summary>
    ProbeLeaseOutstanding,

    /// <summary>The tenant reached its small per-hour cap of probe leases.</summary>
    ProbeCapExceeded,

    /// <summary>
    /// build-connection-wizard (W8, W9): the host the credential would be sent to (read by the Broker from the connection revision row, never from the request) is not
    /// the destination of that revision, or the revision is a Draft that is not submitted or whose scope an Active revision binds to another destination (the binding rule,
    /// owner decision 2026-11-20). The caller-facing text is the one fixed denial text.
    /// </summary>
    HostNotAllowed,

    /// <summary>A run lease named no connection for a relational, mailbox or browser credential, or for a scope a connection revision of the tenant references (D2).</summary>
    HostBindingRequired,

    /// <summary>
    /// A run lease named a connection that is unknown, in another tenant, archived, without an Active revision, or whose credential pair is not the requested scope. One reason for
    /// all of them (and the same caller-facing text), so the answer is no oracle for another tenant's connection ids.
    /// </summary>
    ConnectionScopeMismatch,

    /// <summary>build-email-intake EI-R06: the tenant reached its per-hour cap of email intake CYCLE leases (separate from the probe cap, so intakes and wizard tests cannot starve each other).</summary>
    IntakeCapExceeded,

    /// <summary>build-project-connections part b SE-B03: the tenant reached its per-hour cap of relational QUERY TEST leases (own cap, separate from the probe cap, the run quota and the intake cap).</summary>
    QueryTestCapExceeded,

    /// <summary>build-project-connections D4: the run's project (or "outside a project") has no live link with an Approved revision to the connection the lease names.</summary>
    ProjectNotLinked,

    /// <summary>build-project-connections D4: the link grants only picked operations and the lease request's operation key is missing or not among them.</summary>
    OperationNotAllowed,

    /// <summary>
    /// build-project-connections D4, D9: the link's login cannot be issued: no login on a connection that has one, a login of another target type, a frozen pair whose provenance no longer holds (SE-P01),
    /// or a pair the connection replaced (SE-P07).
    /// </summary>
    LinkLoginInvalid,

    /// <summary>
    /// build-project-connections R3-B5, SE-R05: every policy check passed (run, link, provenance, scope, hosts, quota) and the secret backend answered "not found" for the login's entry (a static secret missing, or a
    /// dynamic role nobody created). Decided ONLY from the backend's not-found result, after all policy checks, so a caller that fails policy never learns whether an entry exists. Any other backend failure is the
    /// generic issuance failure (503).
    /// </summary>
    LoginNotInVault,

    /// <summary>build-project-connections-b L2: the tenant reached its per-hour cap of LinkLoginCheck leases (own cap, separate from the probe cap, the run quota, the intake cap and the query test cap).</summary>
    LinkLoginCheckCapExceeded,

    /// <summary>build-send-email-step: the project's approved link to the mailbox connection does not carry the separate "Send email" permission (the lease asked for the email.send operation).</summary>
    SendNotAllowed,

    /// <summary>build-send-email-step: the mailbox connection's Active revision is not approved for sending (no "can send email" details a second person approved).</summary>
    ConnectionNotSendable,
}
