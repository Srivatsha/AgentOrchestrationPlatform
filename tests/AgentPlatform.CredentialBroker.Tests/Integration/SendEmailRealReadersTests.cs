// File: SendEmailRealReadersTests.cs
// build-send-email-step: the Broker's REAL readers over the real tables of the test database (migration 0078 applied), with rows arranged by plain SQL inside the seeded Dev Tenant
// (SendEmailSeed: one project, one Mailbox connection with an Active revision, one link). They prove what the unit tests assume:
//   * EfRunLeaseConnectionReader returns the Active revision's IMAP destination as the connection's server AND its approved SMTP host and port only when "can send email" is on;
//   * SqlRevisionBindingReader returns the revision's SendDestination (the approved SMTP host and port; null when sending is off), and the real binding policy then allows a MailboxSend only at
//     that destination;
//   * EfProjectConnectionLinkReader returns AllowSend of the APPROVED revision, and nothing for a Pending-only link (it is not a link yet), a revision of another tenant or a removed link.
// No tenant, user or database is created; the rows are removed at the end.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.CredentialHosts.Infrastructure;
using AgentPlatform.TestShared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>The Broker's real readers over arranged rows.</summary>
public sealed class SendEmailRealReadersTests
{
    private static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>Opens a Broker context over the test database.</summary>
    /// <returns>The context.</returns>
    private static CredentialBrokerDbContext Db() => new(new DbContextOptionsBuilder<CredentialBrokerDbContext>().UseSqlServer(ConnectionString).Options);

    /// <summary>Builds the real credential host policy over the real binding reader.</summary>
    /// <returns>The policy.</returns>
    private static CredentialHostPolicy Policy() =>
        new(new SqlRevisionBindingReader(() => ConnectionString, NullLogger<SqlRevisionBindingReader>.Instance), NullLogger<CredentialHostPolicy>.Instance);

    /// <summary>A sendable connection: the lease reader carries the IMAP server and the approved SMTP host and port.</summary>
    [Fact]
    public async Task RunLeaseReader_CarriesTheApprovedSmtpDestination_OnlyWhenSendingIsOn()
    {
        await using var on = await SendEmailSeed.CreateAsync(ConnectionString);
        await using var off = await SendEmailSeed.CreateAsync(ConnectionString, sendEnabled: false);
        await using var db = Db();
        var reader = new EfRunLeaseConnectionReader(db);

        var sendable = await reader.FindActiveAsync(SendEmailSeed.TenantId, on.ConnectionId);
        Assert.NotNull(sendable);
        Assert.Equal("imap.corp.example", sendable!.ServerName);
        Assert.Equal(993, sendable.ServerPort);
        Assert.Equal("smtp.corp.example", sendable.SmtpServer);
        Assert.Equal(587, sendable.SmtpPort);
        Assert.Equal(on.RevisionId, sendable.RevisionId);

        var notSendable = await reader.FindActiveAsync(SendEmailSeed.TenantId, off.ConnectionId);
        Assert.NotNull(notSendable);
        Assert.Null(notSendable!.SmtpServer);
        Assert.Null(notSendable.SmtpPort);

        Assert.Null(await reader.FindActiveAsync(Guid.Parse("11111111-1111-1111-1111-111111111112"), on.ConnectionId));
    }

    /// <summary>The real binding reader and policy: a send is allowed only at the approved SMTP destination of the Active revision; the IMAP server, another port and a connection with sending off are refused.</summary>
    [Fact]
    public async Task BindingReader_AllowsASendOnlyAtTheApprovedSmtpDestination()
    {
        await using var on = await SendEmailSeed.CreateAsync(ConnectionString);
        await using var off = await SendEmailSeed.CreateAsync(ConnectionString, sendEnabled: false);
        var policy = Policy();
        CredentialHostQuery Q(SendEmailSeed seed, string server, int port, CredentialHostPurpose purpose) =>
            new(SendEmailSeed.TenantId, "Mailbox", seed.ScopeName, CredentialHostNormalizer.FromServer(server, port).Value!, CredentialRevisionState.Active, purpose, seed.RevisionId);

        Assert.True((await policy.EvaluateAsync(Q(on, "smtp.corp.example", 587, CredentialHostPurpose.MailboxSend), default)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await policy.EvaluateAsync(Q(on, "imap.corp.example", 993, CredentialHostPurpose.MailboxSend), default)).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, (await policy.EvaluateAsync(Q(on, "smtp.corp.example", 25, CredentialHostPurpose.MailboxSend), default)).Refusal);
        Assert.Equal(CredentialHostRefusal.SendNotApproved, (await policy.EvaluateAsync(Q(off, "smtp.corp.example", 587, CredentialHostPurpose.MailboxSend), default)).Refusal);
        Assert.True((await policy.EvaluateAsync(Q(on, "imap.corp.example", 993, CredentialHostPurpose.MailboxIntake), default)).MayDeliver);

        var binding = await new SqlRevisionBindingReader(() => ConnectionString, NullLogger<SqlRevisionBindingReader>.Instance).ReadAsync(SendEmailSeed.TenantId, on.RevisionId, default);
        Assert.Equal("smtp.corp.example", binding!.SendDestination!.Name);
        Assert.Equal(587, binding.SendDestination.Port);
    }

    /// <summary>The link reader returns AllowSend of the approved revision; a Pending-only link is not a link; another tenant's id and a removed link return nothing.</summary>
    [Fact]
    public async Task LinkReader_ReturnsAllowSend_OfTheApprovedRevision_Only()
    {
        await using var allowed = await SendEmailSeed.CreateAsync(ConnectionString, allowSend: true);
        await using var denied = await SendEmailSeed.CreateAsync(ConnectionString, allowSend: false);
        await using var pending = await SendEmailSeed.CreateAsync(ConnectionString, linkStatus: "Pending", allowSend: true);
        await using var removed = await SendEmailSeed.CreateAsync(ConnectionString);
        await removed.ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", SendEmailSeed.MakerId), ("@L", removed.LinkId));
        await using var db = Db();
        var reader = new EfProjectConnectionLinkReader(db);

        var a = await reader.FindApprovedAsync(SendEmailSeed.TenantId, allowed.ConnectionId, allowed.ProjectId);
        Assert.True(a!.AllowSend);
        Assert.Equal(allowed.LinkRevisionId, a.RevisionId);
        Assert.False((await reader.FindApprovedAsync(SendEmailSeed.TenantId, denied.ConnectionId, denied.ProjectId))!.AllowSend);
        Assert.Null(await reader.FindApprovedAsync(SendEmailSeed.TenantId, pending.ConnectionId, pending.ProjectId));
        Assert.Null(await reader.FindApprovedAsync(SendEmailSeed.TenantId, removed.ConnectionId, removed.ProjectId));
        Assert.Null(await reader.FindApprovedAsync(Guid.Parse("11111111-1111-1111-1111-111111111112"), allowed.ConnectionId, allowed.ProjectId));
        Assert.Null(await reader.FindApprovedAsync(SendEmailSeed.TenantId, allowed.ConnectionId, Guid.NewGuid()));
    }
}
