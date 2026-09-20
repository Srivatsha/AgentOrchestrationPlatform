// File: CredentialRequest.cs
// The single input shape both IPolicyEvaluator.EvaluateAsync and ICredentialBroker.RequestAsync
// take, per component-technical-specification.md §11. A use-case input shape, not a Domain
// entity - it has no behavior of its own, it just carries what the caller asked for.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// What a caller (Agent Runtime) is asking the Broker for: a scope, on behalf of a specific
/// run, with an optional caller-requested TTL that the Broker may shorten but never extend
/// beyond its own configured hard maximum.
/// </summary>
/// <param name="RunId">The run this request is made on behalf of - checked against real run state, never trusted as self-reported.</param>
/// <param name="Scope">The credential scope being requested.</param>
/// <param name="RequestedTtl">
/// An optional caller-requested time-to-live. <see langword="null"/> means "use the
/// component's default." Whatever is supplied here is clamped to the configured hard maximum
/// by <c>CredentialBrokerService</c> - a caller cannot request its way past the ceiling.
/// </param>
public sealed record CredentialRequest(RunId RunId, CredentialScope Scope, TimeSpan? RequestedTtl = null);
