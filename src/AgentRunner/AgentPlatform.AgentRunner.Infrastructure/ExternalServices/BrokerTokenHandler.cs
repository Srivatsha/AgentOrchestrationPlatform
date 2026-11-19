// File: BrokerTokenHandler.cs
// The Runner authenticates to the Credential Broker app to app (build-connector-credentials): every outbound Broker request carries a short-lived service
// token with the BROKER's audience, minted for exactly the run's tenant (ServiceTokenIssuer.MintForBroker).
//
// Properties:
//  - The tenant comes ONLY from the ambient ServiceCallScope, which the Runner establishes from the validated run context (NodeContext.TenantId) around a
//    node's execution and again explicitly around session open and close. It is never read from a request, a header or an argument. A call made outside a
//    scope is refused here before any byte is sent: an unscoped call has no tenant to bind the token to.
//  - The token is minted per request and never cached beyond its own short lifetime (the issuer's lifetime, at most five minutes); a leaked token is
//    nearly worthless and is valid only at the Broker.
//  - The token is never logged and never put in an exception message.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary>Adds the tenant-scoped, Broker-audience service token to every outbound Credential Broker request.</summary>
public sealed class BrokerTokenHandler : DelegatingHandler
{
    private readonly ServiceTokenIssuer _issuer;

    /// <summary>Creates the handler.</summary>
    /// <param name="issuer">Mints the per-request token.</param>
    public BrokerTokenHandler(ServiceTokenIssuer issuer)
    {
        _issuer = issuer;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the tenant of the current call from the ServiceCallScope; refuse (no request is sent) when there is none.
    /// 2. Mint a Broker-audience token for that tenant and set it as the Bearer credential, replacing anything already there.
    /// 3. Send the request.
    /// </remarks>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var tenantId = ServiceCallScope.TenantId
            ?? throw new InvalidOperationException("A Credential Broker call was made outside a ServiceCallScope; no tenant to scope the Broker token to.");

        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _issuer.MintForBroker(tenantId));
        return base.SendAsync(request, cancellationToken);
    }
}
