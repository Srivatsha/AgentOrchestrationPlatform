// File: ServiceTokenHostClaimTests.cs
// The Runner's service tokens carry a signed "host" claim with the minting machine's name (build-connector-credentials part 1b). It is for the audit trail
// only: the Credential Broker and the Platform API record it as the REPORTED host and never base a decision on it. Both Mint (Platform API audience) and
// MintForBroker (Broker audience) must carry it, next to the claims that were already there.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.IdentityModel.Tokens.Jwt;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using Microsoft.Extensions.Options;

using Xunit;

/// <summary>Host claim tests for <see cref="ServiceTokenIssuer"/>.</summary>
public sealed class ServiceTokenHostClaimTests
{
    private static ServiceTokenIssuer Issuer() =>
        new(Options.Create(new ServiceAuthOptions { PrivateKeyPem = AgentPlatform.AgentRunner.Tests.TestSupport.ServiceTestKeys.GeneratedPrivatePem }), TimeProvider.System);

    /// <summary>Both mint paths add the signed host claim, and the existing claims are unchanged.</summary>
    [Fact]
    public void BothMintPaths_CarryTheSignedHostClaim()
    {
        var issuer = Issuer();
        var tenant = Guid.NewGuid();
        foreach (var (raw, audience) in new[] { (issuer.Mint(tenant), "agentplatform-platform-api-internal"), (issuer.MintForBroker(tenant), "agentplatform-credential-broker") })
        {
            var token = new JwtSecurityTokenHandler().ReadJwtToken(raw);
            Assert.Equal(Environment.MachineName, token.Claims.Single(c => c.Type == ServiceTokenIssuer.HostClaim).Value);
            Assert.Equal("host", ServiceTokenIssuer.HostClaim);
            Assert.Contains(audience, token.Audiences);
            Assert.Equal(tenant.ToString(), token.Claims.Single(c => c.Type == "tenant_id").Value);
            Assert.Equal("service", token.Claims.Single(c => c.Type == "token_use").Value);
            Assert.Equal("agent-runner", token.Claims.Single(c => c.Type == "client_id").Value);
        }
    }
}
