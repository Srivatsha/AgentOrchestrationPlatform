// File: CredentialHostModel.cs
// The consumer contract of "allowed hosts per credential scope" (build-connection-wizard, deliverable 7; threat model connection-wizard.md section 5.2).
//
// A credential scope (tenant, target type, scope name) may carry a list of hosts its secret may be sent to. This file holds the types every consumer shares:
//   * CredentialHost / CredentialHostPattern   a NORMALISED destination / list entry; built only by CredentialHostNormalizer (internal constructors), so a consumer
//                                              cannot compare un-normalised text by accident.
//   * CredentialHostQuery / CredentialHostDecision / ICredentialHostPolicy   the question and the answer. THIS IS THE INTERFACE THE BROWSER ENGINE
//                                              (build-browser-engine, purpose BrowserSecureText) CALLS: ask EvaluateAsync with the page origin built by
//                                              CredentialHostNormalizer.FromUrl, deliver the secret only when decision.MayDeliver is true.
//   * ICredentialScopeBindingReader            "does this scope have a list at all?" (bound or unbound), for callers that have no host yet (a run lease without a connection).
//   * CredentialHostList                       the Active entries of a BOUND scope (a scope with no list is represented by null, never by an empty list: an empty list of a
//                                              bound scope refuses every host).
// Pure data and contracts: no I/O, no references, no third-party library.

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>The state of the revision (or equivalent object) whose credential is being decided.</summary>
public enum CredentialRevisionState
{
    /// <summary>A Draft: not yet approved by a second person. A Draft receives a credential only for a host on a BOUND scope's list.</summary>
    Draft = 0,

    /// <summary>Active: approved. An Active HTTP revision keeps today's behaviour for a scope with no list (legacy allow); a Relational scope with no list delivers to nobody (WB-F02).</summary>
    Active = 1,
}

/// <summary>Why the credential is wanted (audit and the unbound-scope rule differ by purpose).</summary>
public enum CredentialHostPurpose
{
    /// <summary>A "Test connection" reachability probe by the Runner (kind Reachability). A scope with no list keeps today's behaviour for an Active revision (legacy allow).</summary>
    ConnectionTest = 0,

    /// <summary>The wizard's sample request. A scope with no list NEVER delivers for this purpose (WA-F02: a new capability, nothing to stay compatible with).</summary>
    SampleRequest = 1,

    /// <summary>A database introspection job.</summary>
    Introspection = 2,

    /// <summary>A real call of a run.</summary>
    RunCall = 3,

    /// <summary>The browser engine typing a secret into a page. A scope with no list NEVER delivers for this purpose.</summary>
    BrowserSecureText = 4,

    /// <summary>The wizard's credentialed test request (kind TestRequest: a GET or HEAD of a path under the base URL). A scope with no list NEVER delivers for this purpose (WA-F02).</summary>
    TestRequest = 5,

    /// <summary>Email intake (build-email-intake EI-C05): a poll cycle or a mailbox Test/Discover job. A scope with no list NEVER delivers for this purpose (a new capability, nothing to stay compatible with).</summary>
    MailboxIntake = 6,
}

/// <summary>The outcome class of a host decision.</summary>
public enum CredentialHostOutcome
{
    /// <summary>Do not deliver the credential.</summary>
    Refuse = 0,

    /// <summary>The host is on the scope's bound list.</summary>
    Allow = 1,

    /// <summary>The scope has no list and the revision is Active: today's behaviour (any permitted host), for HTTP purposes only. Never for a Relational scope (WB-F02). Audited with hostPolicy NoListLegacyAllow.</summary>
    NoListLegacyAllow = 2,
}

/// <summary>The specific reason of a refusal.</summary>
public enum CredentialHostRefusal
{
    /// <summary>Not a refusal.</summary>
    None = 0,

    /// <summary>The host could not be normalised (or was missing).</summary>
    HostInvalid = 1,

    /// <summary>The target type or scope name is malformed.</summary>
    ScopeInvalid = 2,

    /// <summary>The scope is bound and the host (or port) matches no Active entry.</summary>
    HostNotListed = 3,

    /// <summary>The scope has no list and the revision is a Draft: a Draft never receives a credential for an unbound scope.</summary>
    NoListDraft = 4,

    /// <summary>The scope has no list and the purpose or target type does not allow legacy behaviour (browser secure text, the wizard's test and sample requests, and every purpose of a Relational scope: WB-F02).</summary>
    NoListNotPermitted = 5,

    /// <summary>The list could not be read: fail closed.</summary>
    ListUnavailable = 6,
}

/// <summary>Whether a scope has a host list at all.</summary>
public enum CredentialScopeBindingState
{
    /// <summary>No list was ever approved for the scope (legacy behaviour for Active HTTP revisions only; a Relational scope with no list delivers to nobody).</summary>
    Unbound = 0,

    /// <summary>The scope has a list (possibly with no entries: every host is then refused).</summary>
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

    /// <summary>True when <see cref="Name"/> is an IP literal; an IP literal matches only an identical literal entry, never a name and never a wildcard.</summary>
    public bool IsIpLiteral { get; }

    /// <summary>A display form safe for logs and the Console: <c>host:port</c> (IPv6 in brackets).</summary>
    public string Display => IsIpLiteral && Name.Contains(':') ? "[" + Name + "]:" + Port : Name + ":" + Port;
}

/// <summary>A normalised list entry: an exact host or a one-label wildcard (<c>*.suffix</c>) and an explicit port. Built only by <see cref="CredentialHostNormalizer"/>.</summary>
public sealed record CredentialHostPattern
{
    /// <summary>Creates a pattern (internal: only the normaliser produces one).</summary>
    /// <param name="name">The normalised host, IP text, or <c>*.</c> plus a normalised suffix.</param>
    /// <param name="port">The explicit port.</param>
    /// <param name="isWildcard">True for a <c>*.suffix</c> pattern.</param>
    internal CredentialHostPattern(string name, int port, bool isWildcard)
    {
        Name = name;
        Port = port;
        IsWildcard = isWildcard;
    }

    /// <summary>The normalised pattern text as stored (<c>api.example.com</c>, <c>203.0.113.5</c> or <c>*.example.com</c>).</summary>
    public string Name { get; }

    /// <summary>The explicit port.</summary>
    public int Port { get; }

    /// <summary>True when the pattern is <c>*.suffix</c>.</summary>
    public bool IsWildcard { get; }

    /// <summary>A display form for the Console and logs: <c>pattern:port</c>.</summary>
    public string Display => Name.Contains(':') ? "[" + Name + "]:" + Port : Name + ":" + Port;
}

/// <summary>One Active entry of a bound scope's list.</summary>
/// <param name="EntryId">The entry id (recorded in audit as the matched entry).</param>
/// <param name="Pattern">The normalised pattern.</param>
public sealed record CredentialHostEntry(Guid EntryId, CredentialHostPattern Pattern);

/// <summary>The Active entries of a BOUND scope. A bound scope with no entries refuses every host. Pending entries are never part of it.</summary>
/// <param name="Entries">The Active entries.</param>
public sealed record CredentialHostList(IReadOnlyList<CredentialHostEntry> Entries);

/// <summary>The question: may the credential of this scope be sent to this host now?</summary>
/// <param name="TenantId">The tenant (from a validated token or claims, never a request body).</param>
/// <param name="TargetType">The credential target type (<c>HttpApi</c>, <c>Relational</c>, <c>Browser</c>, ...).</param>
/// <param name="ScopeName">The credential scope name.</param>
/// <param name="Host">The normalised destination (built by <see cref="CredentialHostNormalizer"/>).</param>
/// <param name="RevisionState">Draft or Active.</param>
/// <param name="Purpose">Why the credential is wanted.</param>
public sealed record CredentialHostQuery(
    Guid TenantId, string TargetType, string ScopeName, CredentialHost Host, CredentialRevisionState RevisionState, CredentialHostPurpose Purpose);

/// <summary>The answer. Deliver the credential only when <see cref="MayDeliver"/> is true.</summary>
/// <param name="Outcome">Allow, NoListLegacyAllow or Refuse.</param>
/// <param name="Refusal">The refusal reason (None unless Refuse).</param>
/// <param name="MatchedEntryId">The Active entry that matched (Allow only).</param>
public sealed record CredentialHostDecision(CredentialHostOutcome Outcome, CredentialHostRefusal Refusal, Guid? MatchedEntryId)
{
    /// <summary>True when the credential may be delivered (Allow or the Active-only legacy allow).</summary>
    public bool MayDeliver => Outcome is CredentialHostOutcome.Allow or CredentialHostOutcome.NoListLegacyAllow;

    /// <summary>Stable audit reason code: HostNotListed, NoListDraft, NoListNotPermitted, ListUnavailable, HostInvalid, ScopeInvalid; null when not refused.</summary>
    public string? ReasonCode => Refusal switch
    {
        CredentialHostRefusal.HostInvalid => "HostInvalid",
        CredentialHostRefusal.ScopeInvalid => "ScopeInvalid",
        CredentialHostRefusal.HostNotListed => "HostNotListed",
        CredentialHostRefusal.NoListDraft => "NoListDraft",
        CredentialHostRefusal.NoListNotPermitted => "NoListNotPermitted",
        CredentialHostRefusal.ListUnavailable => "ListUnavailable",
        _ => null,
    };

    /// <summary>The audit <c>hostPolicy</c> attribute: <c>Listed</c>, <c>NoListLegacyAllow</c> or <c>Refused</c>.</summary>
    public string HostPolicy => Outcome switch
    {
        CredentialHostOutcome.Allow => "Listed",
        CredentialHostOutcome.NoListLegacyAllow => "NoListLegacyAllow",
        _ => "Refused",
    };

    /// <summary>Builds a refusal.</summary>
    /// <param name="refusal">The reason (must not be None).</param>
    /// <returns>The decision.</returns>
    public static CredentialHostDecision Refuse(CredentialHostRefusal refusal) => new(CredentialHostOutcome.Refuse, refusal, null);

    /// <summary>Builds the Allow decision of a matched entry.</summary>
    /// <param name="entryId">The matched Active entry.</param>
    /// <returns>The decision.</returns>
    public static CredentialHostDecision Allowed(Guid entryId) => new(CredentialHostOutcome.Allow, CredentialHostRefusal.None, entryId);

    /// <summary>The legacy allow of an Active revision on an unbound scope.</summary>
    public static CredentialHostDecision LegacyAllow { get; } = new(CredentialHostOutcome.NoListLegacyAllow, CredentialHostRefusal.None, null);
}

/// <summary>
/// The one reusable decision service. Implemented by CredentialHosts.Application (<c>CredentialHostPolicy</c>) over the SQL list reader; consumed by the Broker,
/// the Runner, the connection test worker and the browser engine.
/// </summary>
public interface ICredentialHostPolicy
{
    /// <summary>Decides whether the credential of (tenant, target type, scope) may be sent to the host. Never throws for a decision; fails closed.</summary>
    /// <param name="query">The question.</param>
    /// <param name="cancellationToken">Cancellation (a cancelled call throws OperationCanceledException; any other failure is a ListUnavailable refusal).</param>
    /// <returns>The decision.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A missing host, or a malformed target type or scope name, is refused without reading anything (HostInvalid, ScopeInvalid).
    /// 2. Read the scope's list (no cache). A read failure is ListUnavailable (fail closed).
    /// 3. Apply <see cref="CredentialHostRules.Decide"/>.
    /// </remarks>
    Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken);
}

/// <summary>Answers "does this scope have a host list?" for a caller that has no destination host yet.</summary>
public interface ICredentialScopeBindingReader
{
    /// <summary>Reads whether the scope is bound. Never throws for a read failure: it returns Unavailable (callers fail closed).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Bound, Unbound or Unavailable.</returns>
    Task<CredentialScopeBindingState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);
}
