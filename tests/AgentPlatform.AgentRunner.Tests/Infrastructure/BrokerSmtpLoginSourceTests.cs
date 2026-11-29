// File: BrokerSmtpLoginSourceTests.cs
// Unit tests of the Runner's SMTP login source for the Send email step (build-send-email-step), over a scripted Broker client and a scripted destination binding policy. They prove the order and the
// guards of one send's login: the destination decision comes FIRST (purpose MailboxSend, the Active revision, the approved SMTP host and port) and a refusal requests NO lease; the lease request
// names the connection and the operation key email.send; a Broker denial keeps its explained code; a lease approved for a different server is revoked and refused (HOST_MISMATCH); the material
// must be exactly username and password (else revoked and refused); a good lease is revoked when disposed and its material is cleared; nothing is requested twice (no retry).

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>The send login source over scripted ports.</summary>
public sealed class BrokerSmtpLoginSourceTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();
    private static readonly Guid Revision = Guid.NewGuid();

    private sealed class ScriptedBroker : ICredentialBrokerClient
    {
        public List<CredentialLeaseRequest> Requests { get; } = new();
        public List<Guid> Revoked { get; } = new();
        public Func<CredentialLeaseRequest, CredentialLease>? Respond { get; set; }
        public Exception? Throws { get; set; }

        /// <inheritdoc/>
        public Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (Throws is not null)
            {
                throw Throws;
            }

            return Task.FromResult(Respond!(request));
        }

        /// <inheritdoc/>
        public Task RevokeAsync(CredentialLease lease, CancellationToken ct)
        {
            Revoked.Add(lease.LeaseId);
            return Task.CompletedTask;
        }
    }

    private sealed class ScriptedPolicy : ICredentialHostPolicy
    {
        public CredentialHostDecision Decision { get; set; } = CredentialHostDecision.Allowed;
        public List<CredentialHostQuery> Queries { get; } = new();

        /// <inheritdoc/>
        public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(Decision);
        }
    }

    /// <summary>Builds a Broker lease that answers the request with a good username and password and the given approved server and port.</summary>
    /// <param name="request">The request.</param>
    /// <param name="server">The server.</param>
    /// <param name="port">The port.</param>
    /// <param name="fields">The fields.</param>
    /// <returns>The lease.</returns>
    private static CredentialLease GoodLease(CredentialLeaseRequest request, string server = "smtp.corp.example", int port = 587, Dictionary<string, string>? fields = null) =>
        new(Guid.NewGuid(), request.RunId, new CredentialScope("Mailbox", "link-login"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(2),
            new LeasedSecret(fields ?? new Dictionary<string, string> { ["username"] = "u", ["password"] = "p" }), server, port, Guid.NewGuid(), Guid.NewGuid());

    /// <summary>The login request every test starts from (an upper-case server name that the source must normalise).</summary>
    /// <returns>The request.</returns>
    private static SmtpLoginRequest Request() => new(Tenant, Run, Connection, Revision, "ap-mailbox", "SMTP.Corp.Example.", 587);

    /// <summary>Builds the real BrokerSmtpLoginSource over a scripted Broker client and a scripted host policy.</summary>
    /// <param name="Source">The source.</param>
    /// <param name="Broker">The broker.</param>
    /// <param name="Policy">The policy.</param>
    /// <returns>The source with its two doubles.</returns>
    /// <remarks>
    /// Steps: create the scripted Broker (grants a good lease) and the scripted policy (allows), construct the real source over them with a null logger, return all three so a test can change an answer or read the calls.
    /// </remarks>
    private static (BrokerSmtpLoginSource Source, ScriptedBroker Broker, ScriptedPolicy Policy) Build()
    {
        var broker = new ScriptedBroker { Respond = r => GoodLease(r) };
        var policy = new ScriptedPolicy();
        return (new BrokerSmtpLoginSource(broker, policy, NullLogger<BrokerSmtpLoginSource>.Instance), broker, policy);
    }

    /// <summary>The destination decision is asked first with purpose MailboxSend on the Active revision at the normalised SMTP host; the lease names the connection and email.send; the lease is revoked on dispose.</summary>
    [Fact]
    public async Task GoodPath_DecidesFirst_LeasesForTheSend_AndRevokesOnDispose()
    {
        var (source, broker, policy) = Build();
        var result = await source.AcquireAsync(Request(), CancellationToken.None);

        Assert.NotNull(result.Lease);
        Assert.Null(result.Code);
        var query = Assert.Single(policy.Queries);
        Assert.Equal(CredentialHostPurpose.MailboxSend, query.Purpose);
        Assert.Equal(CredentialRevisionState.Active, query.RevisionState);
        Assert.Equal(Revision, query.RevisionId);
        Assert.Equal("smtp.corp.example", query.Host.Name);
        Assert.Equal(587, query.Host.Port);
        var request = Assert.Single(broker.Requests);
        Assert.Equal(Connection, request.ConnectionId);
        Assert.Equal(MailboxOperationKeys.Send, request.OperationKey);
        Assert.Equal("Mailbox", request.Scope.TargetType);
        Assert.Equal(TimeSpan.FromSeconds(100), request.RequestedTtl);
        Assert.Equal("u", result.Lease!.Credential.Get("username"));
        Assert.NotNull(result.Lease.LinkId);

        await result.Lease.DisposeAsync();
        await result.Lease.DisposeAsync();
        Assert.Single(broker.Revoked);
        Assert.Null(result.Lease.Credential.Get("username"));
    }

    /// <summary>A refused destination (not the approved SMTP host, a Draft, an unreadable binding) requests NO lease.</summary>
    [Theory]
    [InlineData(CredentialHostRefusal.DestinationMismatch)]
    [InlineData(CredentialHostRefusal.SendNotApproved)]
    [InlineData(CredentialHostRefusal.RevisionNotUsable)]
    [InlineData(CredentialHostRefusal.Unavailable)]
    public async Task RefusedDestination_RequestsNoLease(CredentialHostRefusal refusal)
    {
        var (source, broker, policy) = Build();
        policy.Decision = CredentialHostDecision.Refuse(refusal);
        var result = await source.AcquireAsync(Request(), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Equal("HOST_NOT_LISTED", result.Code);
        Assert.Empty(broker.Requests);
    }

    /// <summary>An unnormalisable server name requests nothing and asks the policy nothing.</summary>
    [Fact]
    public async Task InvalidHost_RequestsNothing()
    {
        var (source, broker, policy) = Build();
        var result = await source.AcquireAsync(Request() with { SmtpServer = "bad host/x" }, CancellationToken.None);

        Assert.Equal("HOST_NOT_LISTED", result.Code);
        Assert.Empty(broker.Requests);
        Assert.Empty(policy.Queries);
    }

    /// <summary>A Broker denial with an explained code keeps it; any other denial or failure is LOGIN_REFUSED; one request only (no retry).</summary>
    [Theory]
    [InlineData("PROJECT_NOT_LINKED", "PROJECT_NOT_LINKED")]
    [InlineData("SEND_NOT_ALLOWED", "SEND_NOT_ALLOWED")]
    [InlineData("CONNECTION_NOT_SENDABLE", "CONNECTION_NOT_SENDABLE")]
    [InlineData("OPERATION_NOT_ALLOWED", "OPERATION_NOT_ALLOWED")]
    [InlineData("LINK_LOGIN_INVALID", "LINK_LOGIN_INVALID")]
    [InlineData("LOGIN_NOT_IN_VAULT", "LOGIN_NOT_IN_VAULT")]
    [InlineData("SOMETHING_ELSE", "LOGIN_REFUSED")]
    [InlineData(null, "LOGIN_REFUSED")]
    public async Task BrokerDenial_KeepsAnExplainedCode(string? brokerCode, string expected)
    {
        var (source, broker, _) = Build();
        broker.Throws = new CredentialCheckoutDeniedException("denied", brokerCode);
        var result = await source.AcquireAsync(Request(), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Equal(expected, result.Code);
        Assert.Single(broker.Requests);
    }

    /// <summary>A Broker that cannot be reached is LOGIN_REFUSED (no other source is tried).</summary>
    [Fact]
    public async Task BrokerFailure_IsLoginRefused()
    {
        var (source, broker, _) = Build();
        broker.Throws = new HttpRequestException("down");
        var result = await source.AcquireAsync(Request(), CancellationToken.None);

        Assert.Equal("LOGIN_REFUSED", result.Code);
        Assert.Single(broker.Requests);
    }

    /// <summary>A lease approved for another server or port is revoked and refused: nothing connects.</summary>
    [Theory]
    [InlineData("other.example", 587)]
    [InlineData("smtp.corp.example", 25)]
    public async Task LeaseForAnotherDestination_IsRevoked_AndRefused(string server, int port)
    {
        var (source, broker, _) = Build();
        broker.Respond = r => GoodLease(r, server, port);
        var result = await source.AcquireAsync(Request(), CancellationToken.None);

        Assert.Null(result.Lease);
        Assert.Equal("HOST_MISMATCH", result.Code);
        Assert.Single(broker.Revoked);
    }

    /// <summary>Material with extra, missing or empty fields is revoked and refused.</summary>
    [Theory]
    [InlineData("username")]
    [InlineData("password")]
    public async Task WrongShape_IsRevoked_AndRefused(string only)
    {
        var (source, broker, _) = Build();
        broker.Respond = r => GoodLease(r, fields: new Dictionary<string, string> { [only] = "x" });
        var missing = await source.AcquireAsync(Request(), CancellationToken.None);
        Assert.Equal("SECRET_SHAPE_INVALID", missing.Code);

        broker.Respond = r => GoodLease(r, fields: new Dictionary<string, string> { ["username"] = "u", ["password"] = "p", ["extra"] = "e" });
        var extra = await source.AcquireAsync(Request(), CancellationToken.None);
        Assert.Equal("SECRET_SHAPE_INVALID", extra.Code);

        broker.Respond = r => GoodLease(r, fields: new Dictionary<string, string> { ["username"] = "u", ["password"] = string.Empty });
        var empty = await source.AcquireAsync(Request(), CancellationToken.None);
        Assert.Equal("SECRET_SHAPE_INVALID", empty.Code);
        Assert.Equal(3, broker.Revoked.Count);
    }
}
