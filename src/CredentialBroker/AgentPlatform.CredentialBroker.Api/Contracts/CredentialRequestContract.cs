// File: CredentialRequestContract.cs
// The wire-level shape of a POST /credentials request body - mapped to/from
// Application.Models.CredentialRequest at the boundary, per the Project structure convention's
// "a Domain entity is never serialized directly over the wire" rule (CredentialRequest is an
// Application DTO, not a Domain entity, but the same boundary-mapping discipline applies: the
// wire shape and the internal shape are allowed to diverge independently).

namespace AgentPlatform.CredentialBroker.Api.Contracts;

/// <summary>What a caller (Agent Runtime) POSTs to request a credential lease.</summary>
/// <param name="RunId">The run this request is made on behalf of.</param>
/// <param name="TargetType">The kind of external system the scope applies to.</param>
/// <param name="ScopeName">The named permission level being requested.</param>
/// <param name="ConnectionId">
/// build-connection-wizard: the connection whose Active revision the credential is for. The Broker loads it in the token's tenant, requires its credential pair to equal the
/// requested scope, and derives the destination host from that revision row (a host is never accepted from the request); the credential goes only to that approved destination. Required for relational, mailbox and browser credentials and for any
/// scope a connection revision of the tenant references.
/// </param>
/// <param name="RequestedTtlSeconds">
/// An optional caller-requested TTL in seconds. <see langword="null"/> means "use the
/// component's configured default." Always clamped server-side to the configured hard maximum.
/// </param>
/// <param name="OperationKey">
/// build-project-connections D4: optional, 1 to 200 characters. The connection operation the call is for, asserted by the Runner from the tool's pin; a project link that grants only picked operations
/// refuses a missing or unlisted key (403, code OPERATION_NOT_ALLOWED). Ignored by an All link and by requests that name no connection.
/// </param>
public sealed record CredentialRequestContract(Guid RunId, string TargetType, string ScopeName, int? RequestedTtlSeconds, Guid? ConnectionId = null, string? OperationKey = null);
