// File: BrokerCaller.cs
// WHO is calling the Broker, as established by the Api's authentication (never read from a request body): the registered service client id of the
// validated service token and the single tenant that token is scoped to. The Application layer treats it as already authenticated and already
// authorised for the route's svc.* permission; what it still enforces is that the tenant is the RUN's tenant and that a lease belongs to its caller.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>The authenticated service caller of one Broker request.</summary>
/// <param name="ClientId">The registered service client id (a row of tenancy.ServiceAccounts), from the validated token.</param>
/// <param name="TenantId">The tenant the validated token is scoped to.</param>
public sealed record BrokerCaller(string ClientId, TenantId TenantId);
