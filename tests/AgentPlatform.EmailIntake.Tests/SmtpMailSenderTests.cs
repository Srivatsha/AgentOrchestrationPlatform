// File: SmtpMailSenderTests.cs
// End-to-end tests of the REAL MailKit send adapter (SmtpMailSender) against the in-process fake SMTP listener on 62xx ports (build-send-email-step Definition of Done): plain, HTML with a
// plain-text alternative, attachment, Cc, Bcc and Reply-To, STARTTLS and implicit TLS with the Development pin, a wrong password, a server that refuses a recipient or the message, a refused
// connection, a certificate that is not pinned, the fixed protections (metadata address, plaintext outside Development, rebinding) and the leased material shape. Nothing is retried: the
// connection counter shows one attempt per send.

using System.Net;
using System.Text;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.MailKit;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>The send adapter against a real SMTP conversation.</summary>
public sealed class SmtpMailSenderTests
{
    /// <summary>Builds a validated message with the given parts.</summary>
    /// <param name="subject">The subject.</param>
    /// <param name="text">The text.</param>
    /// <param name="html">The html.</param>
    /// <param name="attachment">The attachment.</param>
    /// <param name="cc">The cc.</param>
    /// <param name="bcc">The bcc.</param>
    /// <param name="replyTo">The reply to.</param>
    /// <returns>The message.</returns>
    private static OutgoingMail Mail(string subject = "Invoice exceptions", string text = "Please review.", string? html = null, OutgoingAttachment? attachment = null, string[]? cc = null, string[]? bcc = null, string? replyTo = null) =>
        new("ap-robot@corp.example", new[] { "ap-team@demo.local", "requester@demo.local" }, cc ?? Array.Empty<string>(), bcc ?? Array.Empty<string>(), replyTo, subject, text, html, attachment);

    /// <summary>Builds the leased login of the fake server, or with a chosen password.</summary>
    /// <param name="password">The password.</param>
    /// <returns>The credential.</returns>
    private static MailboxCredential Credential(string? password = null) =>
        new(new Dictionary<string, string> { ["username"] = FakeSmtpServer.User, ["password"] = password ?? FakeSmtpServer.Password });

    /// <summary>Builds the real SMTP sender with a policy that pins the given server's certificate.</summary>
    /// <param name="server">The server.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="resolve">The resolve.</param>
    /// <returns>The sender.</returns>
    private static SmtpMailSender Sender(FakeSmtpServer? server, string environment = "Development", Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) =>
        new(Adapter.Policy(Adapter.Options(server?.SpkiSha256), environment), resolve);

    /// <summary>Builds the target for the fake server on loopback.</summary>
    /// <param name="server">The server.</param>
    /// <param name="security">The security.</param>
    /// <returns>The target.</returns>
    private static SmtpTarget Target(FakeSmtpServer server, string security = MailboxSecurityModes.StartTls) => new("127.0.0.1", server.Port, security);

    /// <summary>A plain message is delivered with STARTTLS: envelope, headers, authenticated user and Message-Id all match, and the result carries the same Message-Id.</summary>
    [Fact]
    public async Task Plain_StartTls_IsDelivered()
    {
        await using var server = new FakeSmtpServer(62561);
        var result = await Sender(server).SendAsync(Target(server), Credential(), Mail(), CancellationToken.None);

        var received = Assert.Single(server.Received);
        Assert.Equal("ap-robot@corp.example", received.MailFrom);
        Assert.Equal(new[] { "ap-team@demo.local", "requester@demo.local" }, received.Recipients);
        Assert.Equal(FakeSmtpServer.User, received.AuthenticatedUser);
        Assert.Contains("Subject: Invoice exceptions", received.Data, StringComparison.Ordinal);
        Assert.Contains("From: ap-robot@corp.example", received.Data, StringComparison.Ordinal);
        Assert.Contains("To: ap-team@demo.local, requester@demo.local", received.Data, StringComparison.Ordinal);
        Assert.Contains("Please review.", received.Data, StringComparison.Ordinal);
        Assert.Contains("Message-Id: <" + result.MessageId + ">", received.Data, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("@corp.example", result.MessageId, StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.MachineName, received.Data + result.MessageId, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, server.Connections);
    }

    /// <summary>Implicit TLS works the same way.</summary>
    [Fact]
    public async Task Plain_ImplicitTls_IsDelivered()
    {
        await using var server = new FakeSmtpServer(62562, implicitTls: true);
        await Sender(server).SendAsync(Target(server, MailboxSecurityModes.ImplicitTls), Credential(), Mail(), CancellationToken.None);
        Assert.Single(server.Received);
    }

    /// <summary>The standalone listener tool's mode (AcceptAnyLogin): any user name and password is accepted over STARTTLS and implicit TLS, and the per-message callback is called with the envelope and the data. Without the switch the same login is refused.</summary>
    [Fact]
    public async Task AcceptAnyLogin_AcceptsAnyCredentials_AndCallsBack()
    {
        var seen = new List<ReceivedMail>();
        await using var server = new FakeSmtpServer(62592) { AcceptAnyLogin = true, OnReceived = seen.Add };
        var anyone = new MailboxCredential(new Dictionary<string, string> { ["username"] = "whoever", ["password"] = "whatever" });

        await Sender(server).SendAsync(Target(server), anyone, Mail(bcc: new[] { "audit@demo.local" }), CancellationToken.None);

        var received = Assert.Single(server.Received);
        Assert.Equal("whoever", received.AuthenticatedUser);
        Assert.Same(received, Assert.Single(seen));
        Assert.Contains("audit@demo.local", received.Recipients);
        Assert.DoesNotContain("Bcc:", received.Data, StringComparison.OrdinalIgnoreCase);

        await using var strict = new FakeSmtpServer(62593);
        var refused = await Assert.ThrowsAsync<MailboxException>(() => Sender(strict).SendAsync(Target(strict), anyone, Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.AuthFailed, refused.Code);
    }

    /// <summary>An HTML message carries both an HTML part and the plain-text alternative.</summary>
    [Fact]
    public async Task Html_CarriesBothParts()
    {
        await using var server = new FakeSmtpServer(62563);
        var composed = new OutgoingMailComposer_Probe().Compose("<p>Hello <b>team</b></p>");
        await Sender(server).SendAsync(Target(server), Credential(), composed, CancellationToken.None);
        var data = Assert.Single(server.Received).Data;
        Assert.Contains("multipart/alternative", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("text/plain", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("text/html", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<p>Hello <b>team</b></p>", data, StringComparison.Ordinal);
    }

    /// <summary>The attachment arrives with its sanitised name and its bytes (base64).</summary>
    [Fact]
    public async Task Attachment_IsDelivered()
    {
        await using var server = new FakeSmtpServer(62564);
        var bytes = Encoding.UTF8.GetBytes("id,total\n1,10\n");
        await Sender(server).SendAsync(Target(server), Credential(), Mail(attachment: new OutgoingAttachment("results.csv", "text/csv", bytes)), CancellationToken.None);
        var data = Assert.Single(server.Received).Data;
        Assert.Contains("Content-Disposition: attachment", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("results.csv", data, StringComparison.Ordinal);
        Assert.Contains("text/csv", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("id,total", data, StringComparison.Ordinal);

        var binary = new byte[] { 0, 1, 2, 3, 250, 251, 252, 253, 254, 255 };
        await Sender(server).SendAsync(Target(server), Credential(), Mail(attachment: new OutgoingAttachment("scan.pdf", "application/pdf", binary)), CancellationToken.None);
        Assert.Contains(Convert.ToBase64String(binary), server.Received[1].Data, StringComparison.Ordinal);
    }

    /// <summary>Cc and Reply-To are headers; Bcc is an envelope recipient only and NEVER appears in the message data.</summary>
    [Fact]
    public async Task CcBccReplyTo_Handled()
    {
        await using var server = new FakeSmtpServer(62565);
        await Sender(server).SendAsync(Target(server), Credential(), Mail(cc: new[] { "cc@demo.local" }, bcc: new[] { "hidden@demo.local" }, replyTo: "boss@demo.local"), CancellationToken.None);
        var received = Assert.Single(server.Received);
        Assert.Contains("hidden@demo.local", received.Recipients);
        Assert.Contains("cc@demo.local", received.Recipients);
        Assert.Contains("Cc: cc@demo.local", received.Data, StringComparison.Ordinal);
        Assert.Contains("Reply-To: boss@demo.local", received.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden@demo.local", received.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("Bcc:", received.Data, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A non-ASCII subject and body are encoded, not mangled.</summary>
    [Fact]
    public async Task NonAscii_IsEncoded()
    {
        await using var server = new FakeSmtpServer(62566);
        await Sender(server).SendAsync(Target(server), Credential(), Mail(subject: "Rechnung für Müller", text: "Größe: 10 €"), CancellationToken.None);
        var data = Assert.Single(server.Received).Data;
        Assert.Contains("=?utf-8?", data, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\r\nBcc:", data, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A wrong password is AUTH_FAILED, nothing is delivered and there is exactly one connection (no retry).</summary>
    [Fact]
    public async Task WrongPassword_IsAuthFailed_NotRetried()
    {
        await using var server = new FakeSmtpServer(62567);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => Sender(server).SendAsync(Target(server), Credential("wrong"), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.AuthFailed, ex.Code);
        Assert.Empty(server.Received);
        Assert.Equal(1, server.Connections);
    }

    /// <summary>A server that refuses a recipient, or the message data, is SEND_REFUSED and the message text never appears in the exception.</summary>
    [Fact]
    public async Task ServerRefusal_IsSendRefused()
    {
        await using var server = new FakeSmtpServer(62568) { RefuseRecipient = "requester@demo.local" };
        var ex = await Assert.ThrowsAsync<MailboxException>(() => Sender(server).SendAsync(Target(server), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailSendErrorCodes.Refused, ex.Code);
        Assert.DoesNotContain("requester", ex.Message, StringComparison.Ordinal);
        Assert.Empty(server.Received);

        await using var refusing = new FakeSmtpServer(62569) { RefuseData = true };
        var ex2 = await Assert.ThrowsAsync<MailboxException>(() => Sender(refusing).SendAsync(Target(refusing), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailSendErrorCodes.Refused, ex2.Code);
        Assert.Empty(refusing.Received);
    }

    /// <summary>F6: a connection dropped after DATA was accepted is OUTCOME_UNKNOWN (not a plain failure), with its plain sentence, and nothing is retried (one connection).</summary>
    [Fact]
    public async Task ConnectionDroppedAfterData_IsOutcomeUnknown_AndNotRetried()
    {
        await using var server = new FakeSmtpServer(62573) { DropAfterData = true };
        var ex = await Assert.ThrowsAsync<MailboxException>(() => Sender(server).SendAsync(Target(server), Credential(), Mail(), CancellationToken.None));

        Assert.Equal(MailSendErrorCodes.OutcomeUnknown, ex.Code);
        Assert.Equal("The mail server did not confirm delivery; the email may or may not have been sent. It was not retried.", MailSendErrorText.For(ex.Code));
        Assert.Equal(1, server.Connections);
        Assert.Empty(server.Received);
    }

    /// <summary>Every message carries Auto-Submitted: auto-generated, so autoresponders do not answer it (mail loops).</summary>
    [Fact]
    public async Task EveryMessage_CarriesAutoSubmitted()
    {
        await using var server = new FakeSmtpServer(62574);
        await Sender(server).SendAsync(Target(server), Credential(), Mail(), CancellationToken.None);

        Assert.Contains("Auto-Submitted: auto-generated", Assert.Single(server.Received).Data, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Nothing listens on the port: CONNECT_FAILED.</summary>
    [Fact]
    public async Task ConnectionRefused_IsConnectFailed()
    {
        var ex = await Assert.ThrowsAsync<MailboxException>(() => Sender(null).SendAsync(new SmtpTarget("127.0.0.1", 62570, MailboxSecurityModes.StartTls), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.ConnectFailed, ex.Code);
    }

    /// <summary>Certificate validation is on: a self-signed certificate that is not the pinned one is TLS_FAILED and no login is sent.</summary>
    [Fact]
    public async Task UnpinnedCertificate_IsTlsFailed()
    {
        await using var server = new FakeSmtpServer(62571);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => Sender(null).SendAsync(Target(server), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.TlsFailed, ex.Code);
        Assert.Empty(server.Received);
    }

    /// <summary>The fixed protections apply: a metadata address, loopback outside Development, plaintext outside Development and a port that does not exist are SERVER_NOT_ALLOWED before any socket opens.</summary>
    [Fact]
    public async Task FixedProtections_RefuseBeforeConnecting()
    {
        var production = Sender(null, "Production");
        foreach (var target in new[]
        {
            new SmtpTarget("169.254.169.254", 587, MailboxSecurityModes.StartTls),
            new SmtpTarget("127.0.0.1", 587, MailboxSecurityModes.StartTls),
            new SmtpTarget("smtp.example.com", 25, MailboxSecurityModes.None),
            new SmtpTarget("smtp.example.com", 70000, MailboxSecurityModes.StartTls),
            new SmtpTarget("smtp.example.com", 587, "plaintext"),
        })
        {
            var ex = await Assert.ThrowsAsync<MailboxException>(() => production.SendAsync(target, Credential(), Mail(), CancellationToken.None));
            Assert.Equal(MailboxErrorCodes.ServerNotAllowed, ex.Code);
        }

        // "none" is accepted only on port 25 even in Development (and a metadata address stays refused in Development).
        var development = Sender(null);
        var onWrongPort = await Assert.ThrowsAsync<MailboxException>(() => development.SendAsync(new SmtpTarget("127.0.0.1", 587, MailboxSecurityModes.None), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, onWrongPort.Code);
        var metadata = await Assert.ThrowsAsync<MailboxException>(() => development.SendAsync(new SmtpTarget("169.254.169.254", 25, MailboxSecurityModes.None), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, metadata.Code);
    }

    /// <summary>A name that resolves to a mix of public and metadata addresses is refused as a rebinding signal (ADDRESS_NOT_ALLOWED), and an unresolvable name is DNS_FAILED.</summary>
    [Fact]
    public async Task Rebinding_AndDnsFailure()
    {
        var mixed = Sender(null, "Production", (_, _) => Task.FromResult(new[] { IPAddress.Parse("203.0.113.10"), IPAddress.Parse("169.254.169.254") }));
        var ex = await Assert.ThrowsAsync<MailboxException>(() => mixed.SendAsync(new SmtpTarget("smtp.supplier.example", 587, MailboxSecurityModes.StartTls), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.AddressNotAllowed, ex.Code);

        var missing = Sender(null, "Production", (_, _) => throw new System.Net.Sockets.SocketException());
        var dns = await Assert.ThrowsAsync<MailboxException>(() => missing.SendAsync(new SmtpTarget("nowhere.example", 587, MailboxSecurityModes.StartTls), Credential(), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.DnsFailed, dns.Code);
    }

    /// <summary>The leased material must be exactly a user name and a password; otherwise SECRET_SHAPE_INVALID and no connection is made.</summary>
    [Fact]
    public async Task MaterialShape_IsChecked()
    {
        await using var server = new FakeSmtpServer(62572);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => Sender(server).SendAsync(Target(server), new MailboxCredential(new Dictionary<string, string> { ["username"] = "u" }), Mail(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.SecretShapeInvalid, ex.Code);
        Assert.Equal(0, server.Connections);
    }

    /// <summary>Probe that composes an HTML message through the real composer so the adapter test sends what the step would send.</summary>
    private sealed class OutgoingMailComposer_Probe
    {
        /// <summary>Composes an HTML message through the real composer.</summary>
        /// <param name="html">The html.</param>
        /// <returns>The message.</returns>
        /// <remarks>
        /// Steps: draft with the HTML body and format html; compose; fail the test when the composer refuses.
        /// </remarks>
        public OutgoingMail Compose(string html)
        {
            Assert.True(OutgoingMailComposer.TryCompose(new OutgoingMailDraft("ap-robot@corp.example", "ap-team@demo.local", null, null, null, "HTML test", html, "html"), null, out var mail, out _));
            return mail!;
        }
    }
}
