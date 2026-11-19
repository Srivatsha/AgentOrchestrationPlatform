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
public sealed record CredentialRequest(RunId RunId, CredentialScope Scope, BrokerCaller Caller, TimeSpan? RequestedTtl = null);
