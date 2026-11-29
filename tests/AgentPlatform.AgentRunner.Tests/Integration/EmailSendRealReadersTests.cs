// File: EmailSendRealReadersTests.cs
// build-send-email-step: the Runner's REAL readers of the send step over the real tables of the test database (migration 0078 applied), with rows arranged by plain SQL inside the seeded Dev Tenant
// (SendEmailSeed: one project, one Mailbox connection with an Active revision and, when asked, approved SMTP details, one project link):
//   * SqlMailSendConnectionReader returns the connection's approved send facts (server, port, security, Send as, pair) from the ACTIVE revision, nothing when sending is off, nothing for another tenant;
//   * SqlProjectConnectionLinkGate answers for the operation email.send: Allowed with the Send permission, SendNotAllowed without it (also for a link on All data), NotLinked for a Pending-only link and for
//     another project; and a link with the permission still lets the read operations through exactly as before.
// No tenant, user or database is created; the rows are removed at the end.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.TestShared;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>The Runner's real send readers.</summary>
public sealed class EmailSendRealReadersTests
{
    private static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>Builds the real project link gate over the test database for an optional project.</summary>
    /// <param name="project">The project.</param>
    /// <returns>The gate.</returns>
    private static SqlProjectConnectionLinkGate Gate(Guid? project) =>
        new(ConnectionString, new FakeAttribution { ProjectId = project }, NullLogger<SqlProjectConnectionLinkGate>.Instance);

    /// <summary>The send facts come from the Active revision's approved details; a connection with sending off, and a foreign tenant, read as null.</summary>
    [Fact]
    public async Task ConnectionReader_ReturnsTheApprovedSendFacts()
    {
        await using var on = await SendEmailSeed.CreateAsync(ConnectionString, linkStatus: null);
        await using var off = await SendEmailSeed.CreateAsync(ConnectionString, sendEnabled: false, linkStatus: null);
        var reader = new SqlMailSendConnectionReader(ConnectionString);

        var facts = await reader.FindAsync(SendEmailSeed.TenantId, on.ConnectionId, default);

        Assert.NotNull(facts);
        Assert.Equal(("smtp.corp.example", 587, "startTls", "ap-robot@corp.example"), (facts!.SmtpServer, facts.SmtpPort, facts.SmtpSecurity, facts.SendAs));
        Assert.Equal(("Mailbox", on.ScopeName, on.RevisionId, on.ConnectionName), (facts.TargetType, facts.ScopeName, facts.RevisionId, facts.Name));
        Assert.Null(await reader.FindAsync(SendEmailSeed.TenantId, off.ConnectionId, default));
        Assert.Null(await reader.FindAsync(Guid.Parse("11111111-1111-1111-1111-111111111112"), on.ConnectionId, default));
        Assert.Null(await reader.FindAsync(SendEmailSeed.TenantId, Guid.NewGuid(), default));
    }

    /// <summary>The real gate for email.send: the permission decides, a Pending-only link and another project are not linked, and the read operations are unaffected.</summary>
    [Fact]
    public async Task Gate_DecidesTheSendOperationOnTheLinksPermission()
    {
        await using var allowed = await SendEmailSeed.CreateAsync(ConnectionString, allowSend: true);
        await using var denied = await SendEmailSeed.CreateAsync(ConnectionString, allowSend: false);
        await using var pending = await SendEmailSeed.CreateAsync(ConnectionString, linkStatus: "Pending", allowSend: true);
        var run = Guid.NewGuid();

        var ok = await Gate(allowed.ProjectId).CheckAsync(SendEmailSeed.TenantId, run, allowed.ConnectionId, MailboxOperationKeys.Send, default);
        Assert.Equal(ProjectLinkGateResult.Allowed, ok.Result);
        Assert.Equal(allowed.ConnectionName, ok.ConnectionName);

        var noPermission = await Gate(denied.ProjectId).CheckAsync(SendEmailSeed.TenantId, run, denied.ConnectionId, MailboxOperationKeys.Send, default);
        Assert.Equal(ProjectLinkGateResult.SendNotAllowed, noPermission.Result);
        Assert.Equal(denied.ConnectionName, noPermission.ConnectionName);
        Assert.Equal(ProjectLinkGateResult.Allowed, (await Gate(denied.ProjectId).CheckAsync(SendEmailSeed.TenantId, run, denied.ConnectionId, null, default)).Result);

        Assert.Equal(ProjectLinkGateResult.NotLinked, (await Gate(pending.ProjectId).CheckAsync(SendEmailSeed.TenantId, run, pending.ConnectionId, MailboxOperationKeys.Send, default)).Result);
        Assert.Equal(ProjectLinkGateResult.NotLinked, (await Gate(Guid.NewGuid()).CheckAsync(SendEmailSeed.TenantId, run, allowed.ConnectionId, MailboxOperationKeys.Send, default)).Result);
        Assert.Equal(ProjectLinkGateResult.NotLinked, (await Gate(null).CheckAsync(SendEmailSeed.TenantId, run, allowed.ConnectionId, MailboxOperationKeys.Send, default)).Result);
        Assert.Equal(ProjectLinkGateResult.NotLinked, (await Gate(allowed.ProjectId).CheckAsync(Guid.Parse("11111111-1111-1111-1111-111111111112"), run, allowed.ConnectionId, MailboxOperationKeys.Send, default)).Result);
    }
}
