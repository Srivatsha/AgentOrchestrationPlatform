// File: BrokerTokenHandlerTests.cs
// The Runner's Credential Broker authentication (build-connector-credentials part 2): BrokerTokenHandler adds a Broker-audience service token minted for
// exactly the run's tenant (from the ServiceCallScope) to every outbound Broker request, refuses an unscoped call before anything is sent, mints a fresh
// token per request (never cached), and never writes the token to a log.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.IdentityModel.Tokens.Jwt;
using System.Net;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Extensions.Options;

using Xunit;

/// <summary>Tests of the Broker token handler.</summary>
public sealed class BrokerTokenHandlerTests
{
    /// <summary>A terminal handler that records the Authorization header of each request and answers 200.</summary>
    private sealed class Capture : HttpMessageHandler
    {
        public List<string?> Tokens { get; } = new();

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Tokens.Add(request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static (HttpClient Client, Capture Capture) Build()
    {
        var issuer = new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions { PrivateKeyPem = ServiceTestKeys.GeneratedPrivatePem }), TimeProvider.System);
        var capture = new Capture();
        var handler = new BrokerTokenHandler(issuer) { InnerHandler = capture };
        return (new HttpClient(handler) { BaseAddress = new Uri("http://broker.test") }, capture);
    }

    /// <summary>The token carries the Broker audience, the run's tenant, the registered client and the service marker, and differs on every request.</summary>
    [Fact]
    public async Task EachRequest_CarriesAFreshBrokerAudienceTokenForTheRunsTenant()
    {
        var (client, capture) = Build();
        var tenant = Guid.NewGuid();
        using (ServiceCallScope.ForTenant(tenant))
        {
            await client.PostAsync("/credentials", new StringContent("{}"));
            await client.PostAsync("/credentials/revoke", new StringContent("{}"));
        }

        Assert.Equal(2, capture.Tokens.Count);
        Assert.NotEqual(capture.Tokens[0], capture.Tokens[1]);
        var token = new JwtSecurityTokenHandler { MapInboundClaims = false }.ReadJwtToken(capture.Tokens[0]);
        Assert.Contains("agentplatform-credential-broker", token.Audiences);
        Assert.DoesNotContain("agentplatform-platform-api-internal", token.Audiences);
        Assert.Equal(tenant.ToString(), token.Claims.First(c => c.Type == "tenant_id").Value);
        Assert.Equal("agent-runner", token.Claims.First(c => c.Type == "client_id").Value);
        Assert.Equal("service", token.Claims.First(c => c.Type == "token_use").Value);
        Assert.True(token.ValidTo - token.ValidFrom <= TimeSpan.FromMinutes(5));
    }

    /// <summary>A call outside any scope is refused before a request is sent, and the failure text carries no token or tenant.</summary>
    [Fact]
    public async Task AnUnscopedCall_IsRefusedBeforeAnythingIsSent()
    {
        var (client, capture) = Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.PostAsync("/credentials", new StringContent("{}")));

        Assert.Equal(0, capture.Calls);
        Assert.Contains("ServiceCallScope", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>The tenant is the scope's, whatever the request body or a pre-set header says: nothing a request carries can change it.</summary>
    [Fact]
    public async Task TheTenant_ComesOnlyFromTheScope()
    {
        var (client, capture) = Build();
        var scoped = Guid.NewGuid();
        using (ServiceCallScope.ForTenant(scoped))
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials") { Content = new StringContent("{\"tenantId\":\"" + Guid.NewGuid() + "\"}") };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "forged-token");
            request.Headers.TryAddWithoutValidation("X-Tenant-Id", Guid.NewGuid().ToString());
            await client.SendAsync(request);
        }

        var token = new JwtSecurityTokenHandler { MapInboundClaims = false }.ReadJwtToken(capture.Tokens.Single());
        Assert.Equal(scoped.ToString(), token.Claims.First(c => c.Type == "tenant_id").Value);
    }
}
