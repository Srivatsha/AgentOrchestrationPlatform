// File: CredentialRequest.cs
// The single input shape both IPolicyEvaluator.EvaluateAsync and ICredentialBroker.RequestAsync take, per component-technical-specification.md §11.
// A use-case input shape, not a Domain entity - it has no behavior of its own, it just carries what the caller asked for.
// build-connector-credentials: it now also carries the authenticated Caller (client id and tenant from the validated service token). The tenant is
// never a request-body field; the policy evaluator confirms it equals the run's own tenant.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// What a caller (Agent Runtime) is asking the Broker for: a scope, on behalf of a specific
/// run, with an optional caller-requested TTL that the Broker may shorten but never extend
/// beyond its own configured hard maximum.
/// </summary>
/// <param name="RunId">The run this request is made on behalf of - checked against real run state, never trusted as self-reported.</param>
/// <param name="Scope">The credential scope being requested.</param>
/// <param name="Caller">The authenticated service caller (client id and token tenant); the tenant is confirmed against the run's own tenant.</param>
/// <param name="RequestedTtl">
/// An optional caller-requested time-to-live. <see langword="null"/> means "use the
/// component's default." Whatever is supplied here is clamped to the configured hard maximum
/// by <c>CredentialBrokerService</c> - a caller cannot request its way past the ceiling.
/// </param>
/// <param name="ConnectionId">
/// build-connection-wizard (W9): the connection whose revision the credential is for. The Broker loads it IN THE TOKEN'S TENANT, takes its Active revision, requires the
/// revision's (target type, scope) to equal <paramref name="Scope"/> and derives the destination host from that revision row (the binding rule). Required for relational,
/// mailbox and browser credentials and for any scope a connection revision of the tenant references (D2); optional only for a plain Credential asset scope no connection uses.
/// </param>
/// <param name="OperationKey">
/// build-project-connections D4: the connection operation the call is for (1 to 200 characters), asserted by the Runner from the tool's pin. Needed when the project's link grants only picked
/// operations (Selected): a missing or unlisted key is denied OperationNotAllowed. Ignored for an All link and for requests that name no connection.
/// </param>
public sealed record CredentialRequest(RunId RunId, CredentialScope Scope, BrokerCaller Caller, TimeSpan? RequestedTtl = null, Guid? ConnectionId = null, string? OperationKey = null);

/// <summary>
/// What the Broker reads about a connection's ACTIVE revision for a run lease (build-connection-wizard W9): the credential pair and the destination host, from the rows
/// themselves. Read-only.
/// </summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="TargetType">The Active revision's credential target type, or null when it has none.</param>
/// <param name="ScopeName">The Active revision's credential scope name, or null when it has none.</param>
/// <param name="BaseUrl">The Active revision's base URL (HTTP connections).</param>
/// <param name="ServerName">The relational details' server of that revision, when it has details (relational connections); otherwise null.</param>
/// <param name="ServerPort">The relational details' port, when it has details.</param>
/// <param name="RevisionId">The Active revision id (the credential host policy decides on the revision row).</param>
/// <param name="SmtpServer">build-send-email-step: the Active revision's approved SMTP server (a mailbox revision with "can send email" on), else null.</param>
/// <param name="SmtpPort">The approved SMTP port, else null.</param>
public sealed record RunLeaseConnection(Guid ConnectionId, string? TargetType, string? ScopeName, string BaseUrl, string? ServerName = null, int? ServerPort = null, Guid? RevisionId = null, string? SmtpServer = null, int? SmtpPort = null);
