// File: SendEmailConnectionTests.cs
// build-send-email-step, the Catalog side over the REAL SQL stores of the test database, inside the SEEDED Dev Tenant with the seeded users Aaron Author (maker) and Maya Approver (checker); no tenant,
// user or database is created and the rows each test adds are removed at the end:
//   * "This connection can send email" (SMTP server, port, security, Send as) is saved with the Draft revision, is part of the revision hash (a change after submission makes the old echo stale), shows in
//     the approver's diff, and activates only through a SECOND person: the author is refused (ConnectorMakerCheckerException); refused details store nothing (masked codes, never a value); the
//     Microsoft 365 (graph) protocol cannot carry send details;
//   * the project link's separate Send permission: it cannot be asked for on a connection that cannot send (CONNECTION_CANNOT_SEND), a request is a new Pending revision a second person approves
//     (the requester is refused), a change of the permission alone is a ChangeData revision, a change to nothing is NO_CHANGE, and the approved revision carries the permission to the views and the table;
//   * the approval re-check refuses a revision that asks to send when the connection stopped being approved for sending.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.TestShared;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Send details on the connection and the Send permission on the link.</summary>
[Collection(SchemaMutatingCollection.Name)]
public sealed class SendEmailConnectionTests
{
    /// <summary>Builds the SMTP half of a connection's mailbox details input.</summary>
    /// <param name="server">The server.</param>
    /// <param name="port">The port.</param>
    /// <param name="security">The security.</param>
    /// <param name="sendAs">The send as.</param>
    /// <returns>The send input.</returns>
    private static MailboxSendInput Smtp(string server = "smtp.corp.example", int? port = 587, string? security = "startTls", string? sendAs = "ap-robot@corp.example") => new(server, port, security, sendAs);

    /// <summary>Builds an IMAP details input that carries the given send block.</summary>
    /// <param name="send">The send.</param>
    /// <returns>The details input.</returns>
    private static MailboxDetailsInput ImapWithSend(MailboxSendInput? send) => new("imap", "imap.example.test", 993, "implicitTls", null, send);

    /// <summary>The seeded maker (Aaron Author) acting in the Dev Tenant with the given provider set.</summary>
    /// <param name="providers">The providers.</param>
    /// <returns>The actor.</returns>
    private static MailboxActor Maker(params string[] providers) => MailboxWizardSupport.Act(SendEmailSeed.TenantId, SendEmailSeed.MakerId, ConnectionWizardSupport.MakerCodes, providers);

    /// <summary>The seeded checker (Maya Approver) acting in the Dev Tenant with the given provider set.</summary>
    /// <param name="providers">The providers.</param>
    /// <returns>The actor.</returns>
    private static MailboxActor Checker(params string[] providers) => MailboxWizardSupport.Act(SendEmailSeed.TenantId, SendEmailSeed.CheckerId, ConnectionWizardSupport.CheckerCodes, providers);

    // ------------------------------------------------------------------ connection

    /// <summary>The hash covers the send block (and is unchanged for a connection that cannot send).</summary>
    [Fact]
    public void RevisionHash_CoversTheSendDetails_AndIsUnchangedWithoutThem()
    {
        var content = new ConnectionRevisionContent("mailbox:details", "{}", "Mailbox", MailboxWizardSupport.Scope, 1000);
        var plain = new MailboxDetailsRecord("imap", "imap.example.test", 993, "implicitTls", null);
        var send = plain with { Send = new MailboxSendRecord("smtp.corp.example", 587, "startTls", "ap-robot@corp.example") };

        Assert.Equal(ConnectionHashes.Revision(content, null, plain), ConnectionHashes.Revision(content, null, plain with { Send = null }));
        Assert.NotEqual(ConnectionHashes.Revision(content, null, plain), ConnectionHashes.Revision(content, null, send));
        Assert.NotEqual(ConnectionHashes.Revision(content, null, send), ConnectionHashes.Revision(content, null, send with { Send = send.Send! with { SmtpServer = "smtp.other.example" } }));
        Assert.NotEqual(ConnectionHashes.Revision(content, null, send), ConnectionHashes.Revision(content, null, send with { Send = send.Send! with { SendAs = "other@corp.example" } }));
        Assert.NotEqual(ConnectionHashes.Revision(content, null, send), ConnectionHashes.Revision(content, null, send with { Send = send.Send! with { SmtpPort = 465, SmtpSecurity = "implicitTls" } }));
    }

    /// <summary>Saved, submitted, diffed, stale after a change, refused for the author and approved by a second person; the Active revision keeps its send details.</summary>
    [Fact]
    public async Task SendDetails_AreSaved_Hashed_Diffed_AndApprovedBySomeoneElse()
    {
        var maker = Maker("imap");
        var checker = Checker("imap");
        var name = "send-it-wiz-" + Guid.NewGuid().ToString("N")[..10];
        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(name, details: ImapWithSend(Smtp())), default);
        try
        {
            Assert.Equal(
                "1|smtp.corp.example|587|startTls|ap-robot@corp.example",
                await TextAsync("SELECT CONCAT(SendEnabled, N'|', SmtpServer, N'|', SmtpPort, N'|', SmtpSecurity, N'|', SendAsAddress) FROM connectors.MailboxConnectionDetails WHERE RevisionId = @R AND TenantId = @T;", ("@R", saved.RevisionId), ("@T", SendEmailSeed.TenantId)));
            var first = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
            var firstView = await checker.Approvals.GetAsync(first.SubmissionId, default);

            // The SMTP server changes after the submission: the old echo can no longer be approved.
            await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(name, saved.ConnectionId, details: ImapWithSend(Smtp(server: "smtp2.corp.example"))), default);
            var stale = await Assert.ThrowsAnyAsync<Exception>(() => checker.Approvals.ApproveAsync(first.SubmissionId, firstView.RevisionRowVersion, EchoOf(firstView), default));
            Assert.True(stale is AgentCatalogConflictException or AgentCatalogPreconditionRequiredException, stale.GetType().Name);

            var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);
            var author = MailboxWizardSupport.Act(SendEmailSeed.TenantId, SendEmailSeed.MakerId, ConnectionWizardSupport.CheckerCodes, "imap");
            var authorView = await author.Approvals.GetAsync(submission.SubmissionId, default);
            await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => author.Approvals.ApproveAsync(submission.SubmissionId, authorView.RevisionRowVersion, EchoOf(authorView), default));

            var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
            Assert.Contains(view.Revision, c => c.Field == "canSendEmail" && c.After == "yes");
            Assert.Contains(view.Revision, c => c.Field == "smtpServer" && c.After == "smtp2.corp.example");
            Assert.Contains(view.Revision, c => c.Field == "smtpPort" && c.After == "587");
            Assert.Contains(view.Revision, c => c.Field == "smtpSecurity" && c.After == "startTls");
            Assert.Contains(view.Revision, c => c.Field == "sendAs" && c.After == "ap-robot@corp.example");
            await checker.Approvals.ApproveAsync(submission.SubmissionId, view.RevisionRowVersion, EchoOf(view), default);

            Assert.Equal("Active", await TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
            Assert.Equal("1|smtp2.corp.example", await TextAsync("SELECT CONCAT(SendEnabled, N'|', SmtpServer) FROM connectors.MailboxConnectionDetails WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        }
        finally
        {
            await RemoveConnectionAsync(saved.ConnectionId, saved.DefinitionId);
        }
    }

    /// <summary>Refused send details (bad server, port, security, plaintext off port 25, bad Send as, a connection that is not IMAP) store nothing and report masked codes, never a value.</summary>
    [Fact]
    public async Task InvalidSendDetails_AreRefused_WithMaskedCodes()
    {
        var maker = Maker("imap", "graph");
        var cases = new (MailboxDetailsInput Input, string Code, string Path)[]
        {
            (ImapWithSend(Smtp(server: "bad host/x")), "SERVER_INVALID", "$.mailbox.send.smtpServer"),
            (ImapWithSend(Smtp(port: 70000)), "PORT_INVALID", "$.mailbox.send.smtpPort"),
            (ImapWithSend(Smtp(security: "plaintext")), "SECURITY_INVALID", "$.mailbox.send.smtpSecurity"),
            (ImapWithSend(Smtp(port: 587, security: "none")), "SECURITY_INVALID", "$.mailbox.send.smtpSecurity"),
            (ImapWithSend(Smtp(sendAs: "Name <a@b.example>")), "SEND_AS_INVALID", "$.mailbox.send.sendAs"),
            (ImapWithSend(Smtp(sendAs: "a@b.example\r\nBcc: x@y.example")), "SEND_AS_INVALID", "$.mailbox.send.sendAs"),
            (new MailboxDetailsInput("graph", null, null, null, "ap@example.test", Smtp()), "SEND_NOT_AVAILABLE", "$.mailbox.send"),
        };
        foreach (var (input, code, path) in cases)
        {
            var refused = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save(details: input), default));
            Assert.Contains(refused.Details!, d => d.Code == code && d.Path == path);
            Assert.DoesNotContain(refused.Details!, d => d.Message.Contains("bad host", StringComparison.Ordinal) || d.Message.Contains("Bcc", StringComparison.Ordinal));
        }
    }

    /// <summary>The send block is optional: a save without it stores SendEnabled = 0 and no SMTP value.</summary>
    [Fact]
    public async Task WithoutSendDetails_StoresNone()
    {
        var maker = Maker("imap");
        var saved = await maker.Wizard.SaveDraftAsync(MailboxWizardSupport.Save("send-it-plain-" + Guid.NewGuid().ToString("N")[..10]), default);
        try
        {
            Assert.Equal("0|", await TextAsync("SELECT CONCAT(SendEnabled, N'|', SmtpServer) FROM connectors.MailboxConnectionDetails WHERE RevisionId = @R;", ("@R", saved.RevisionId)));
        }
        finally
        {
            await RemoveConnectionAsync(saved.ConnectionId, saved.DefinitionId);
        }
    }

    // ------------------------------------------------------------------ link

    /// <summary>Builds the project-link service rig over the real stores for the fixed connection rows of a seed.</summary>
    /// <param name="seed">The seed.</param>
    /// <returns>The rig.</returns>
    /// <remarks>
    /// Steps: take the seed's fixed connection, revision, scope and project; build the rig the link service tests use; return it.
    /// </remarks>
    private static ProjectConnectionLinkServiceTests.Rig RigFor(SendEmailSeed seed)
    {
        var rig = new ProjectConnectionLinkServiceTests.Rig { W = new LinkWorld(SendEmailSeed.TenantId, SendEmailSeed.MakerId, SendEmailSeed.CheckerId, seed.ProjectId, seed.ProjectId), Stranger = SendEmailSeed.CheckerId };
        rig.Access.Owner(SendEmailSeed.MakerId, seed.ProjectId);
        return rig;
    }

    /// <summary>The permission cannot be asked for on a connection whose Active revision is not approved for sending.</summary>
    [Fact]
    public async Task SendPermission_CannotBeAskedFor_OnAConnectionThatCannotSend()
    {
        await using var seed = await SendEmailSeed.CreateAsync(ConnectionString, sendEnabled: false, linkStatus: null);
        var rig = RigFor(seed);

        var ex = await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => rig.Maker.RequestAsync(new CreateLinkCommand(seed.ConnectionId, seed.ProjectId, seed.AssetId, "all", null, AllowSend: true), CancellationToken.None));
        Assert.Equal(("CONNECTION_CANNOT_SEND", 400), (ex.Code, ex.Status));

        // Without the permission the same request is fine (read-only link).
        var made = await rig.Maker.RequestAsync(new CreateLinkCommand(seed.ConnectionId, seed.ProjectId, seed.AssetId, "all", null), CancellationToken.None);
        Assert.Equal("0", await TextAsync("SELECT CONVERT(NVARCHAR(5), AllowSend) FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", made.RevisionId)));
    }

    /// <summary>A request with the permission is a Pending revision; the requester is refused as approver; a second person approves; the views and the table carry the permission; changing only the permission is a ChangeData revision, never a no-op.</summary>
    [Fact]
    public async Task SendPermission_RequestApproveChange()
    {
        await using var seed = await SendEmailSeed.CreateAsync(ConnectionString, linkStatus: null);
        var rig = RigFor(seed);

        var made = await rig.Maker.RequestAsync(new CreateLinkCommand(seed.ConnectionId, seed.ProjectId, seed.AssetId, "all", null, AllowSend: true), CancellationToken.None);
        Assert.Equal("WaitingForApproval", made.Status);
        var pending = await rig.Checker.GetRevisionAsync(made.RevisionId, CancellationToken.None);
        Assert.True(pending.AllowSend);
        Assert.Null(pending.PreviousAllowSend);
        Assert.True(pending.CanApprove);

        var own = rig.As(SendEmailSeed.MakerId, "connectors.publish");
        await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => own.ApproveAsync(made.RevisionId, null, CancellationToken.None));
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", made.RevisionId)));

        await rig.Checker.ApproveAsync(made.RevisionId, "ok", CancellationToken.None);
        Assert.Equal("Approved|1", await TextAsync("SELECT CONCAT(Status, N'|', AllowSend) FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", made.RevisionId)));
        var row = Assert.Single(await rig.Maker.ListForProjectAsync(seed.ProjectId, CancellationToken.None));
        Assert.True(row.AllowSend);

        // Same content again is nothing; switching only the permission off is a data change that waits for approval and leaves the approved revision in force.
        var same = await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => rig.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(seed.AssetId, "all", null, AllowSend: true), CancellationToken.None));
        Assert.Equal("NO_CHANGE", same.Code);
        var off = await rig.Maker.ChangeAsync(made.LinkId, new ChangeLinkCommand(seed.AssetId, "all", null, AllowSend: false), CancellationToken.None);
        Assert.Equal("ChangeData", await TextAsync("SELECT ChangeKind FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", off.RevisionId)));
        var change = await rig.Checker.GetRevisionAsync(off.RevisionId, CancellationToken.None);
        Assert.False(change.AllowSend);
        Assert.True(change.PreviousAllowSend);
        row = Assert.Single(await rig.Maker.ListForProjectAsync(seed.ProjectId, CancellationToken.None));
        Assert.True(row.AllowSend); // the approved revision still allows sending until the change is approved

        await rig.Checker.ApproveAsync(off.RevisionId, null, CancellationToken.None);
        row = Assert.Single(await rig.Maker.ListForProjectAsync(seed.ProjectId, CancellationToken.None));
        Assert.False(row.AllowSend);
    }

    /// <summary>The approval re-check: a revision that asks to send is refused (LINK_CHANGED) when the connection is no longer approved for sending.</summary>
    [Fact]
    public async Task Approval_RefusesASendRevision_WhenTheConnectionStoppedBeingSendable()
    {
        // A Pending revision that asks to send, on a connection whose Active revision is not approved for sending (a forged or stale row: the request path would have refused it).
        await using var seed = await SendEmailSeed.CreateAsync(ConnectionString, sendEnabled: false, linkStatus: "Pending", allowSend: true);
        var rig = RigFor(seed);

        var ex = await Assert.ThrowsAsync<ProjectConnectionLinkException>(() => rig.Checker.ApproveAsync(seed.LinkRevisionId!.Value, null, CancellationToken.None));

        Assert.Equal("LINK_CHANGED", ex.Code);
        Assert.Equal("Pending", await TextAsync("SELECT Status FROM connectors.ProjectConnectionLinkRevisions WHERE RevisionId = @R;", ("@R", seed.LinkRevisionId)));
    }

    /// <summary>Removes a connection created through the wizard, best effort.</summary>
    private static async Task RemoveConnectionAsync(Guid connectionId, Guid definitionId)
    {
        string[] statements =
        {
            "UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;",
            "DELETE FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C;",
            "DELETE FROM connectors.MailboxConnectionDetails WHERE ConnectionId = @C;",
            "DELETE FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;",
            "DELETE FROM connectors.Connections WHERE ConnectionId = @C;",
            "DELETE FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D;",
            "DELETE FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;",
        };
        foreach (var statement in statements)
        {
            try
            {
                await ExecAsync(statement, ("@C", connectionId), ("@D", definitionId));
            }
            catch (Microsoft.Data.SqlClient.SqlException)
            {
                // a guard refused the delete: the unique rows stay, named send-it-*, harmless
            }
        }
    }
}
