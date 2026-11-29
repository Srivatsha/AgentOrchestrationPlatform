// File: SmtpMailSender.cs
// The SMTP side of the IMailSender seam (build-send-email-step), on MailKit (Lite) and MimeKit (Lite): no new library, the only project that references them. Send sequence:
//   1. The leased material must be exactly username and password (SECRET_SHAPE_INVALID otherwise); MailboxTargetPolicy.CheckSendServer applies the fixed protections (no server or port
//      list; "none" security only in Development on port 25). The caller has already put the destination to the credential host policy: the login is only issued for the approved host.
//   2. DNS is resolved ONCE; EVERY address must pass the shared classifier (a mixed answer is refused as a rebinding signal); a Socket is connected to the first address under a 30 s budget
//      and handed to MailKit, which therefore never resolves the name again (the same rule as the IMAP client).
//   3. startTls (MANDATORY: MailKit refuses to continue when STARTTLS is not offered) or implicitTls (TLS from the first byte); never an automatic or opportunistic mode. TLS 1.2 or 1.3,
//      revocation checked, the certificate callback accepts only a clean chain or the Development pin on loopback. After connect IsSecure must be true unless the mode is none.
//   4. NTLM, GSSAPI, KERBEROS, ANONYMOUS, XOAUTH2 and OAUTHBEARER are removed before authenticating; no ProtocolLogger is ever constructed (it would write the login).
//   5. The message is built by MimeKit from the VALIDATED OutgoingMail: no header is built by string concatenation, Bcc is never written into the message, the Message-Id is generated here
//      from the From domain (the machine name is not leaked), and the EHLO name is the From domain.
//   6. ONE send attempt. A failure is mapped to a fixed MailboxException code (SEND_REFUSED for a 4xx or 5xx answer to the sender, a recipient or the data); server text is never logged or returned.
//   7. A timeout, dropped connection or I/O error from the moment the message transfer starts (MAIL, RCPT, DATA and the data itself) is OUTCOME_UNKNOWN, not CONNECT_FAILED or TIMEOUT: the server
//      may have accepted the message before the answer was lost. A server ANSWER (4xx, 5xx) stays SEND_REFUSED. (MailKit exposes no "DATA began" signal without a protocol logger, which is forbidden;
//      the boundary is the start of the send call, which is conservative: an unknown outcome is never reported as a plain failure.)
//   8. Every message carries Auto-Submitted: auto-generated (RFC 3834), so autoresponders and mail loops do not answer it.
// There is no retry here and none in the caller: a repeated send could duplicate an email.

using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using MimeKit.Utils;

namespace AgentPlatform.EmailIntake.MailKit;

/// <summary>Sends one message over SMTP with MailKit.</summary>
public sealed class SmtpMailSender : IMailSender
{
    private static readonly TimeSpan ConnectBudget = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SendBudget = TimeSpan.FromSeconds(60);

    private readonly MailboxTargetPolicy _policy;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly TimeProvider _time;

    /// <summary>Creates the sender.</summary>
    /// <param name="policy">The fixed protections and the Development pin.</param>
    /// <param name="resolve">DNS resolution (tests replace it to simulate rebinding); Dns.GetHostAddressesAsync when null.</param>
    /// <param name="time">The clock for the sent time (the system clock when null).</param>
    public SmtpMailSender(MailboxTargetPolicy policy, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null, TimeProvider? time = null)
    {
        _policy = policy;
        _resolve = resolve ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: see the file header, 1 to 6. Every failure disposes the client and the socket before the exception leaves; a caller cancellation is re-thrown as is.
    /// </remarks>
    public async Task<MailSendResult> SendAsync(SmtpTarget target, MailboxCredential credential, OutgoingMail mail, CancellationToken cancellationToken)
    {
        var user = credential.Get("username");
        var password = credential.Get("password");
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
        {
            throw new MailboxException(MailboxErrorCodes.SecretShapeInvalid);
        }

        if (_policy.CheckSendServer(target.Server, target.Port, target.Security) is { } refusal)
        {
            throw new MailboxException(refusal);
        }

        var host = target.Server.Trim().TrimEnd('.');
        var fromDomain = mail.From[(mail.From.IndexOf('@') + 1)..];
        var (socket, address) = await ConnectSocketAsync(host, target.Port, cancellationToken).ConfigureAwait(false);
        var client = new SmtpClient();
        var transferStarted = false;
        try
        {
            client.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
            client.CheckCertificateRevocation = true;
            client.Timeout = (int)SendBudget.TotalMilliseconds;
            client.LocalDomain = fromDomain;
            client.ServerCertificateValidationCallback = MailboxTlsPolicy.CreateCallback(_policy, address);
            var options = target.Security switch
            {
                MailboxSecurityModes.StartTls => SecureSocketOptions.StartTls,
                MailboxSecurityModes.ImplicitTls => SecureSocketOptions.SslOnConnect,
                _ => SecureSocketOptions.None,
            };
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                budget.CancelAfter(ConnectBudget);
                await client.ConnectAsync(socket, host, target.Port, options, budget.Token).ConfigureAwait(false);
            }

            if (target.Security != MailboxSecurityModes.None && !client.IsSecure)
            {
                throw new MailboxException(MailboxErrorCodes.TlsFailed);
            }

            foreach (var mechanism in ImapMailboxClientFactory.RemovedMechanisms)
            {
                client.AuthenticationMechanisms.Remove(mechanism);
            }

            await client.AuthenticateAsync(new NetworkCredential(user, password), cancellationToken).ConfigureAwait(false);
            var message = Build(mail, fromDomain);
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                budget.CancelAfter(SendBudget);
                transferStarted = true;
                await client.SendAsync(message, budget.Token).ConfigureAwait(false);
            }

            await client.DisconnectAsync(true, CancellationToken.None).ConfigureAwait(false);
            // Build always sets the Message-Id; the fallback only satisfies the nullable contract of MimeMessage.MessageId and never reports an empty id.
            return new MailSendResult(message.MessageId ?? MimeUtils.GenerateMessageId(fromDomain), _time.GetUtcNow());
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            var code = ex is MailboxException known ? known.Code : MapFailure(ex);
            if (transferStarted && code is MailboxErrorCodes.Timeout or MailboxErrorCodes.ConnectFailed or MailboxErrorCodes.ProtocolError)
            {
                code = MailSendErrorCodes.OutcomeUnknown;
            }

            throw ex is MailboxException same && same.Code == code ? same : new MailboxException(code);
        }
        finally
        {
            client.Dispose();
            socket.Dispose();
        }
    }

    /// <summary>Builds the MIME message from a validated message.</summary>
    /// <param name="mail">The validated message.</param>
    /// <param name="fromDomain">The From address's domain (for the Message-Id).</param>
    /// <returns>The message: Bcc recipients are on the message for delivery only (MailKit removes the Bcc header before it writes the data).</returns>
    /// <remarks>Steps: addresses are built as MailboxAddress values (never parsed from text); the text part is always set, the HTML part only for an html message; the attachment is added with its sanitised name and media type; the Message-Id and the Date are set here.</remarks>
    internal static MimeMessage Build(OutgoingMail mail, string fromDomain)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(string.Empty, mail.From));
        foreach (var to in mail.To)
        {
            message.To.Add(new MailboxAddress(string.Empty, to));
        }

        foreach (var cc in mail.Cc)
        {
            message.Cc.Add(new MailboxAddress(string.Empty, cc));
        }

        foreach (var bcc in mail.Bcc)
        {
            message.Bcc.Add(new MailboxAddress(string.Empty, bcc));
        }

        if (mail.ReplyTo is not null)
        {
            message.ReplyTo.Add(new MailboxAddress(string.Empty, mail.ReplyTo));
        }

        message.Subject = mail.Subject;
        message.Headers.Add("Auto-Submitted", "auto-generated");
        message.MessageId = MimeUtils.GenerateMessageId(fromDomain);
        message.Date = DateTimeOffset.UtcNow;
        var body = new BodyBuilder { TextBody = mail.TextBody };
        if (mail.HtmlBody is not null)
        {
            body.HtmlBody = mail.HtmlBody;
        }

        if (mail.Attachment is { } attachment)
        {
            body.Attachments.Add(attachment.FileName, attachment.Content, ContentType.Parse(attachment.ContentType));
        }

        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>Maps a MailKit or socket failure to a fixed code (never reads a server answer).</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>A MailboxErrorCodes or MailSendErrorCodes value.</returns>
    internal static string MapFailure(Exception exception) => exception switch
    {
        MailboxException m => m.Code,
        SslHandshakeException => MailboxErrorCodes.TlsFailed,
        System.Security.Authentication.AuthenticationException => MailboxErrorCodes.TlsFailed,
        global::MailKit.Security.AuthenticationException => MailboxErrorCodes.AuthFailed,
        SmtpCommandException c when c.ErrorCode is SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.SenderNotAccepted or SmtpErrorCode.MessageNotAccepted => MailSendErrorCodes.Refused,
        SmtpCommandException => MailSendErrorCodes.Refused,
        SmtpProtocolException => MailboxErrorCodes.ProtocolError,
        NotSupportedException => MailboxErrorCodes.TlsFailed,
        ServiceNotAuthenticatedException => MailboxErrorCodes.AuthFailed,
        SocketException => MailboxErrorCodes.ConnectFailed,
        OperationCanceledException or TimeoutException => MailboxErrorCodes.Timeout,
        IOException => MailboxErrorCodes.ConnectFailed,
        _ => MailboxErrorCodes.ProtocolError,
    };

    /// <summary>Resolves once, validates every address, connects to the first.</summary>
    /// <returns>The connected socket and the address.</returns>
    /// <remarks>
    /// Steps:
    /// 1. An IP literal is used as is; a name is resolved once (failure: DNS_FAILED).
    /// 2. No address, or ANY address the policy refuses: ADDRESS_NOT_ALLOWED (a mixed public and private answer is a rebinding signal).
    /// 3. Connect a TCP socket to the first address within 30 s (failure: CONNECT_FAILED).
    /// </remarks>
    private async Task<(Socket Socket, IPAddress Address)> ConnectSocketAsync(string host, int port, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = new[] { literal };
        }
        else
        {
            try
            {
                addresses = await _resolve(host, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
                throw new MailboxException(MailboxErrorCodes.DnsFailed);
            }
        }

        if (addresses.Length == 0 || addresses.Any(a => !_policy.IsAddressAllowed(a, port)))
        {
            throw new MailboxException(MailboxErrorCodes.AddressNotAllowed);
        }

        var address = addresses[0];
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ConnectBudget);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), budget.Token).ConfigureAwait(false);
            return (socket, address);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            socket.Dispose();
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new MailboxException(MailboxErrorCodes.ConnectFailed);
        }
    }
}
