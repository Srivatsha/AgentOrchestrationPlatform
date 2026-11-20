// File: ProxyAndContextTests.cs
// Pure tests of the caller context: the trusted-proxy rule for X-Forwarded-For (an untrusted peer's header is ignored completely, a trusted peer's is
// walked from the right and the first untrusted hop wins), and the HTTP context factory (real remote address, forwarded address only through a trusted
// proxy, validated claims only, the signed host claim recorded as REPORTED and never as anything verified, the called side, no query string).

using System.Net;
using System.Security.Claims;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace AgentPlatform.Audit.Tests;

/// <summary>Trusted-proxy handling and HTTP caller-context capture.</summary>
public sealed class ProxyAndContextTests
{
    private static readonly AuditServiceInfo Info = new("host-a", 77, "test-service", "9.9.9");

    private static HttpAuditCallerContextFactory Factory(params string[] trusted) => new(new AuditCallerContextBuilder(Info), new TrustedProxyList(trusted));

    private static DefaultHttpContext Http(string peer, string? forwardedFor = null, ClaimsPrincipal? user = null, string path = "/credentials", string? query = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Connection.LocalIpAddress = IPAddress.Parse("10.0.0.5");
        context.Connection.LocalPort = 8443;
        context.Request.Scheme = "https";
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query ?? string.Empty);
        context.Request.Headers.UserAgent = "agent-test/1.0\r\ninjected";
        if (forwardedFor is not null)
        {
            context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        }

        if (user is not null)
        {
            context.User = user;
        }

        return context;
    }

    private static ClaimsPrincipal Service(string? host = "runner-box-7")
    {
        var claims = new List<Claim>
        {
            new("sub", "agent-runner"), new("client_id", "agent-runner"), new("tenant_id", "7b1d0000-0000-0000-0000-000000000001"), new("token_use", "service"),
            new("jti", "jti-123"), new("iss", "agentplatform-agent-runner"), new("aud", "agentplatform-credential-broker"),
        };
        if (host is not null)
        {
            claims.Add(new Claim("host", host));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    /// <summary>An untrusted peer's X-Forwarded-For is ignored: the spoofed value never reaches the record.</summary>
    [Fact]
    public void SpoofedForwardedFor_FromAnUntrustedPeer_IsIgnored()
    {
        var context = Factory("10.1.0.0/16").Build(Http("203.0.113.9", "198.51.100.1, 10.1.0.2"));
        Assert.Equal("203.0.113.9", context.CallerIp);
        Assert.Null(context.ForwardedFor);
    }

    /// <summary>With no trusted proxy configured the header is never used.</summary>
    [Fact]
    public void NoTrustedProxies_MeansNoForwardedFor() => Assert.Null(Factory().Build(Http("10.1.0.2", "198.51.100.1")).ForwardedFor);

    /// <summary>A trusted peer: the right-most untrusted hop is the client; a spoofed left part is ignored.</summary>
    [Fact]
    public void TrustedPeer_YieldsTheRightMostUntrustedHop()
    {
        var factory = Factory("10.1.0.0/16", "192.168.5.5");
        Assert.Equal("198.51.100.1", factory.Build(Http("10.1.0.2", "6.6.6.6, 198.51.100.1, 10.1.0.9")).ForwardedFor);
        Assert.Equal("198.51.100.1", factory.Build(Http("192.168.5.5", "198.51.100.1")).ForwardedFor);
        Assert.Equal("10.1.0.2", factory.Build(Http("10.1.0.2", "10.1.0.2, 10.1.0.3")).ForwardedFor);
        Assert.Equal("10.1.0.2", factory.Build(Http("10.1.0.2")).CallerIp);
    }

    /// <summary>An unparsable hop yields no forwarded address (nothing is guessed), and IPv4-mapped IPv6 peers match their IPv4 range.</summary>
    [Fact]
    public void UnparsableHop_IsNull_AndMappedPeersMatch()
    {
        var factory = Factory("10.1.0.0/16");
        Assert.Null(factory.Build(Http("10.1.0.2", "not-an-ip")).ForwardedFor);
        Assert.Equal("198.51.100.1", factory.Build(Http("::ffff:10.1.0.2", "198.51.100.1")).ForwardedFor);
        Assert.Equal("10.1.0.2", factory.Build(Http("::ffff:10.1.0.2")).CallerIp);
        Assert.Throws<InvalidOperationException>(() => new TrustedProxyList(new[] { "10.0.0.0/99" }));
        Assert.Throws<InvalidOperationException>(() => new TrustedProxyList(new[] { "proxy.example" }));
    }

    /// <summary>An unauthenticated request is Anonymous with no identity fields; claims are not read from an unauthenticated principal.</summary>
    [Fact]
    public void Unauthenticated_IsAnonymous_WithNoIdentity()
    {
        var context = Factory().Build(Http("203.0.113.9", user: new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("client_id", "agent-runner"), new Claim("host", "evil") }))));
        Assert.Equal(AuditPrincipalType.Anonymous, context.PrincipalType);
        Assert.Null(context.ClientId);
        Assert.Null(context.TenantId);
        Assert.Null(context.CallerHostReported);
    }

    /// <summary>A validated service token fills every identity field, and the signed host claim is recorded as REPORTED.</summary>
    [Fact]
    public void ServiceToken_FillsIdentity_AndHostIsReportedOnly()
    {
        var context = Factory().Build(Http("203.0.113.9", user: Service("runner-box-7")));
        Assert.Equal(AuditPrincipalType.Service, context.PrincipalType);
        Assert.Equal("agent-runner", context.ClientId);
        Assert.Equal(Guid.Parse("7b1d0000-0000-0000-0000-000000000001"), context.TenantId);
        Assert.Equal("jti-123", context.TokenId);
        Assert.Equal("agentplatform-agent-runner", context.TokenIssuer);
        Assert.Equal("agentplatform-credential-broker", context.TokenAudience);
        Assert.Equal("runner-box-7", context.CallerHostReported);
        Assert.Null(context.UserId);
        Assert.Null(typeof(AuditCallerContext).GetProperty("CallerHostVerified"));
    }

    /// <summary>The host claim is optional: a token without it is fine and records nothing.</summary>
    [Fact]
    public void HostClaim_IsOptional() => Assert.Null(Factory().Build(Http("203.0.113.9", user: Service(host: null))).CallerHostReported);

    /// <summary>A user principal records the user id (never an email), the persona claim when present and no host.</summary>
    [Fact]
    public void UserToken_RecordsUserIdAndPersona_NotHost()
    {
        var userId = Guid.NewGuid();
        var identity = new ClaimsIdentity(
            new[] { new Claim("ap_principal_kind", "user"), new Claim("sub", userId.ToString()), new Claim("tenant_id", Guid.NewGuid().ToString()), new Claim("persona", "Admin"), new Claim("email", "a@b.example"), new Claim("host", "ignored") },
            "test");
        var context = Factory().Build(Http("203.0.113.9", user: new ClaimsPrincipal(identity)));
        Assert.Equal(AuditPrincipalType.User, context.PrincipalType);
        Assert.Equal(userId, context.UserId);
        Assert.Equal("Admin", context.PersonaAtTime);
        Assert.Null(context.ClientId);
        Assert.Null(context.CallerHostReported);
        Assert.DoesNotContain("a@b.example", context.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The called side is this process, the endpoint is the listening address and the matched route template with no query string, the user
    /// agent has no control characters; with no matched endpoint the path is the fixed marker, never the path text (PA-F02).</summary>
    [Fact]
    public void CalledSide_IsThisProcess_AndTheEndpointHasNoQuery()
    {
        var unmatched = Factory().Build(Http("203.0.113.9", path: "/zz/alice.smith@example.com", query: "?token=abc123456789"));
        Assert.Equal("https://10.0.0.5:8443/[unmatched]", unmatched.CalledEndpoint);

        var http = Http("203.0.113.9", path: "/credentials", query: "?token=abc123456789");
        http.SetEndpoint(new Microsoft.AspNetCore.Routing.RouteEndpoint(_ => Task.CompletedTask, Microsoft.AspNetCore.Routing.Patterns.RoutePatternFactory.Parse("/credentials"), 0, EndpointMetadataCollection.Empty, "credentials"));
        var context = Factory().Build(http);
        Assert.Equal("host-a", context.CalledMachine);
        Assert.Equal(77, context.CalledProcessId);
        Assert.Equal("test-service", context.CalledService);
        Assert.Equal("9.9.9", context.CalledServiceVersion);
        Assert.Equal("https://10.0.0.5:8443/credentials", context.CalledEndpoint);
        Assert.DoesNotContain("abc123456789", context.CalledEndpoint, StringComparison.Ordinal);
        Assert.Equal("agent-test/1.0  injected", context.UserAgent);
    }

    /// <summary>An explicit scope overrides the ambient context and is restored on dispose; outside HTTP the system context is used.</summary>
    [Fact]
    public void Accessor_ScopeOverrides_AndFallsBackToTheSystemContext()
    {
        var builder = new AuditCallerContextBuilder(Info);
        var accessor = new AuditCallerContextAccessor(builder);
        Assert.Equal("system:test-service", accessor.Current.ClientId);
        Assert.Equal(AuditPrincipalType.Service, accessor.Current.PrincipalType);
        Assert.Equal("host-a", accessor.Current.CalledMachine);
        using (accessor.Use(builder.ForService("agent-runner", Guid.Empty, "run-1")))
        {
            Assert.Equal("agent-runner", accessor.Current.ClientId);
            Assert.Equal("run-1", accessor.Current.CorrelationId);
        }

        Assert.Equal("system:test-service", accessor.Current.ClientId);
    }
}
