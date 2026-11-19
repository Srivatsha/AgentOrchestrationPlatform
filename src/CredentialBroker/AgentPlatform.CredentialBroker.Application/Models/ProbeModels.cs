// File: ProbeModels.cs
// The input shapes of the run-less PROBE lease (build-connector-credentials part 3): a request names ONE thing, the connection test id. The tenant is the
// caller's validated token tenant; the target type and scope name are read from the claimed test's connection revision, never from the request.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>A request for a probe lease: the connection test and the authenticated caller. Nothing else is accepted from the wire.</summary>
/// <param name="ConnectionTestId">The claimed connection test the credential is for.</param>
/// <param name="Caller">The authenticated service caller (client id and token tenant).</param>
public sealed record ProbeRequest(Guid ConnectionTestId, BrokerCaller Caller);

/// <summary>
/// What the Broker reads about a connection test from <c>connectors.ConnectionTests</c> joined to its revision: enough to decide whether a probe lease may be
/// issued and for which scope. Read-only; the Broker never writes the test row.
/// </summary>
/// <param name="TestId">The test.</param>
/// <param name="TenantId">The row's tenant.</param>
/// <param name="Status">Pending, Running, Completed or Expired (only Running is eligible).</param>
/// <param name="RevisionStatus">The tested revision's status: Active, or Draft (a Draft is eligible only when its host is on a BOUND scope's allowed-hosts list; build-connection-wizard W8).</param>
/// <param name="TargetType">The revision's credential target type, or null when it has none.</param>
/// <param name="ScopeName">The revision's credential scope name, or null when it has none.</param>
/// <param name="Kind">Reachability, TestRequest or SampleRequest (the row's kind; anything else is refused).</param>
/// <param name="RequestMethod">GET or HEAD, or null (null counts as GET for a Reachability test); anything else is refused.</param>
/// <param name="RevisionBaseUrl">The revision's own base URL, read by the Broker from the revision row (never from the request): the host the credential would be sent to.</param>
public sealed record ProbeTestSnapshot(
    Guid TestId, Guid TenantId, string Status, string RevisionStatus, string? TargetType, string? ScopeName,
    string Kind = "Reachability", string? RequestMethod = null, string? RevisionBaseUrl = null);
