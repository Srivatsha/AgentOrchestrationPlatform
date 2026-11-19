// File: MimeParserTests.cs
// Tests of the MimeKit-based parser: MIME caps and deadlines (EI-C18, EI-C47), body extraction without HTML rendering (EI-C16, EI-C19) and the special-part walker
// (EI-C28). Messages are hand-written raw MIME (MailMessages) so the tests do not depend on a MIME builder.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.MailKit;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Builds raw test messages.</summary>
internal static class MailMessages
{
    /// <summary>A multipart/mixed message with a text body and attachments.</summary>
    /// <param name="from">The From address.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="body">The text body.</param>
    /// <param name="attachments">Attachments (file name, content type, bytes).</param>
    /// <param name="messageId">The Message-ID, or null for a fresh one.</param>
    /// <returns>The raw message.</returns>
    public static string Mixed(string from, string subject, string body, IEnumerable<(string Name, string Type, byte[] Content)> attachments, string? messageId = null)
    {
        var sb = new StringBuilder();
        sb.Append("From: ").Append(from).Append("\r\n");
        sb.Append("To: intake@test.local\r\n");
        sb.Append("Subject: ").Append(subject).Append("\r\n");
        sb.Append("Message-ID: ").Append(messageId ?? "<" + Guid.NewGuid().ToString("N") + "@test.local>").Append("\r\n");
        sb.Append("Date: Thu, 19 Nov 2026 10:00:00 +0000\r\n");
        sb.Append("MIME-Version: 1.0\r\n");
        sb.Append("Content-Type: multipart/mixed; boundary=\"b1\"\r\n\r\n");
        sb.Append("--b1\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n").Append(body).Append("\r\n");
        foreach (var (name, type, content) in attachments)
        {
            sb.Append("--b1\r\nContent-Type: ").Append(type).Append("\r\nContent-Disposition: attachment; filename=\"").Append(name).Append("\"\r\nContent-Transfer-Encoding: base64\r\n\r\n");
            sb.Append(Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks)).Append("\r\n");
        }

        sb.Append("--b1--\r\n");
        return sb.ToString();
    }

    /// <summary>A message whose only body is HTML.</summary>
    /// <param name="html">The HTML.</param>
    /// <returns>The raw message.</returns>
    public static string HtmlOnly(string html) =>
        "From: a@supplier.example\r\nSubject: html\r\nMIME-Version: 1.0\r\nContent-Type: text/html; charset=utf-8\r\n\r\n" + html + "\r\n";

    /// <summary>Bytes of a raw message.</summary>
    public static byte[] Bytes(string raw) => Encoding.UTF8.GetBytes(raw);
}

/// <summary>EI-C18, EI-C47: MIME caps.</summary>
public sealed class MimeLimitsTests
{
    /// <summary>EI-C18: 1,000 levels of nesting are refused without a stack overflow.</summary>
    [Fact]
    public async Task DeepNesting_Refused()
    {
        var sb = new StringBuilder("From: a@b.example\r\nSubject: deep\r\nMIME-Version: 1.0\r\n");
        for (var i = 0; i < 1000; i++)
        {
            sb.Append("Content-Type: multipart/mixed; boundary=\"d").Append(i).Append("\"\r\n\r\n--d").Append(i).Append("\r\n");
        }

        sb.Append("Content-Type: text/plain\r\n\r\nx\r\n");
        var result = await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(sb.ToString()), CancellationToken.None);
        Assert.Equal(IntakeReasonCodes.MimeTooDeep, result.RefusalCode);
    }

    /// <summary>EI-C18: a thousand parts are refused.</summary>
    [Fact]
    public async Task ThousandParts_Refused()
    {
        var parts = Enumerable.Range(0, 1000).Select(i => ("p" + i + ".csv", "text/csv", new byte[] { (byte)'a' }));
        var result = await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(MailMessages.Mixed("a@b.example", "many", "x", parts)), CancellationToken.None);
        Assert.Equal(IntakeReasonCodes.MimeTooManyParts, result.RefusalCode);
    }

    /// <summary>EI-C18: a single header over 16 KiB, and more than 500 headers, are refused.</summary>
    [Fact]
    public async Task HugeHeader_Refused()
    {
        var huge = "From: a@b.example\r\nX-Big: " + new string('h', 20_000) + "\r\nSubject: s\r\n\r\nbody\r\n";
        Assert.Equal(IntakeReasonCodes.HeadersTooLarge, (await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(huge), CancellationToken.None)).RefusalCode);
        var many = new StringBuilder("From: a@b.example\r\n");
        for (var i = 0; i < 600; i++)
        {
            many.Append("X-H").Append(i).Append(": v\r\n");
        }

        many.Append("\r\nbody\r\n");
        Assert.Equal(IntakeReasonCodes.HeadersTooLarge, (await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(many.ToString()), CancellationToken.None)).RefusalCode);
    }

    /// <summary>EI-C18: a MIME bomb (a 20 MiB attachment of zeros) is bounded: the attachment is not held (over the cap) and memory stays bounded.</summary>
    [Fact]
    public async Task MimeBomb_BoundedMemory()
    {
        var raw = MailMessages.Bytes(MailMessages.Mixed("a@b.example", "bomb", "x", new[] { ("zeros.pdf", "application/pdf", new byte[16 * 1024 * 1024]) }));
        GC.Collect();
        var before = GC.GetTotalMemory(true);
        var result = await new MimeKitMailParser().ParseAsync(raw, CancellationToken.None);
        var attachment = Assert.Single(result.Mail!.Attachments);
        Assert.Null(attachment.Content);
        Assert.True(attachment.SizeBytes > IntakeLimits.MaxAttachmentBytes);
        Assert.True(GC.GetTotalMemory(true) - before < 64L * 1024 * 1024);
    }

    /// <summary>EI-C47: a parse that cannot finish within the deadline is PARSE_FAILED.</summary>
    [Fact]
    public async Task SlowParse_DeadlineRefuses()
    {
        var raw = MailMessages.Bytes(MailMessages.Mixed("a@b.example", "slow", new string('x', 5_000_000), Array.Empty<(string, string, byte[])>()));
        var result = await new MimeKitMailParser(TimeSpan.FromMilliseconds(1)).ParseAsync(raw, CancellationToken.None);
        Assert.Equal(IntakeReasonCodes.ParseFailed, result.RefusalCode);
    }

    /// <summary>EI-C47: a single 10 MB line is parsed within bounds (the body read is capped at 1 MiB, the text at 32,000 characters).</summary>
    [Fact]
    public async Task LongLineLiteral_Bounded()
    {
        var raw = MailMessages.Bytes(MailMessages.Mixed("a@b.example", "long", new string('l', 10_000_000), Array.Empty<(string, string, byte[])>()));
        var watch = Stopwatch.StartNew();
        var result = await new MimeKitMailParser().ParseAsync(raw, CancellationToken.None);
        Assert.True(result.Mail!.BodyTruncated);
        Assert.Equal(IntakeLimits.MaxBodyChars, result.Mail.BodyText.Length);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }
}

/// <summary>EI-C16, EI-C19: body extraction.</summary>
public sealed class MailBodyExtractorTests
{
    /// <summary>EI-C16: HTML-only: script and style content dropped, href and src values discarded, visible text kept.</summary>
    [Fact]
    public async Task HtmlOnly_ScriptStyleAndUrlsDropped()
    {
        var html = "<html><head><title>T</title><style>body{background:url(http://track.example/css)}</style><script>alert('x')</script></head>"
            + "<body><p>Invoice <a href=\"http://evil.example/pay\">pay here</a></p><img src=\"http://track.example/pixel.gif\"><div>Total 42</div></body></html>";
        var mail = (await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(MailMessages.HtmlOnly(html)), CancellationToken.None)).Mail!;
        Assert.True(mail.BodyFromHtml);
        Assert.Contains("Invoice", mail.BodyText, StringComparison.Ordinal);
        Assert.Contains("pay here", mail.BodyText, StringComparison.Ordinal);
        Assert.Contains("Total 42", mail.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example", mail.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("track.example", mail.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("alert", mail.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("background", mail.BodyText, StringComparison.Ordinal);
    }

    /// <summary>EI-C16: the text/plain alternative is preferred over HTML.</summary>
    [Fact]
    public async Task TextPartPreferred()
    {
        var raw = "From: a@b.example\r\nSubject: alt\r\nMIME-Version: 1.0\r\nContent-Type: multipart/alternative; boundary=\"a\"\r\n\r\n"
            + "--a\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nplain wins\r\n--a\r\nContent-Type: text/html\r\n\r\n<p>html loses</p>\r\n--a--\r\n";
        var mail = (await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(raw), CancellationToken.None)).Mail!;
        Assert.False(mail.BodyFromHtml);
        Assert.Equal("plain wins", mail.BodyText.Trim());
    }

    /// <summary>EI-C16: a tracking pixel is never fetched: a loopback HTTP listener referenced by the HTML receives zero connections during parsing.</summary>
    [Fact]
    public async Task TrackingPixel_NeverFetched()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var html = $"<img src=\"http://127.0.0.1:{port}/pixel.gif\"><link rel=stylesheet href=\"http://127.0.0.1:{port}/s.css\"><p>hi</p>";
            await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(MailMessages.HtmlOnly(html)), CancellationToken.None);
            await Task.Delay(200);
            Assert.False(listener.Pending());
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>EI-C19: subject encoded-word with CR LF and bidi is sanitised; an unknown charset does not throw.</summary>
    [Fact]
    public async Task EncodedWordAndCharset()
    {
        var raw = "From: a@b.example\r\nSubject: =?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Pay\r\nBcc: x‮")) + "?=\r\nMIME-Version: 1.0\r\n"
            + "Content-Type: text/plain; charset=x-unknown-charset\r\n\r\nbody ÿ text\r\n";
        var mail = (await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(raw), CancellationToken.None)).Mail!;
        Assert.StartsWith("Pay", mail.Subject, StringComparison.Ordinal);
        Assert.EndsWith("Bcc: x", mail.Subject, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', mail.Subject);
        Assert.DoesNotContain('\n', mail.Subject);
        Assert.DoesNotContain('‮', mail.Subject);
        Assert.Contains("body", mail.BodyText, StringComparison.Ordinal);
    }

    /// <summary>EI-C19: the body is capped (covered with a long body).</summary>
    [Fact]
    public async Task BodyCapped()
    {
        var mail = (await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(MailMessages.Mixed("a@b.example", "s", new string('b', 50_000), Array.Empty<(string, string, byte[])>())), CancellationToken.None)).Mail!;
        Assert.True(mail.BodyTruncated);
        Assert.Equal(IntakeLimits.MaxBodyChars, mail.BodyText.Length);
    }
}

/// <summary>EI-C28: special parts.</summary>
public sealed class MailPartWalkerTests
{
    /// <summary>EI-C28: calendar, TNEF, embedded message and S/MIME parts are refused and never recursed into; the PDF inside the embedded message is not extracted.</summary>
    [Fact]
    public async Task SpecialPartsRefusedNotRecursed()
    {
        var embedded = MailMessages.Mixed("inner@b.example", "inner", "inner body", new[] { ("inner.pdf", "application/pdf", AttachmentClassifierTests.Pdf) });
        var raw = "From: a@b.example\r\nSubject: special\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"s\"\r\n\r\n"
            + "--s\r\nContent-Type: text/plain\r\n\r\nouter body\r\n"
            + "--s\r\nContent-Type: text/calendar; method=REQUEST\r\n\r\nBEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n"
            + "--s\r\nContent-Type: application/ms-tnef\r\nContent-Disposition: attachment; filename=\"winmail.dat\"\r\n\r\nxx\r\n"
            + "--s\r\nContent-Type: message/rfc822\r\n\r\n" + embedded + "\r\n"
            + "--s\r\nContent-Type: application/pkcs7-mime; smime-type=enveloped-data\r\nContent-Disposition: attachment; filename=\"smime.p7m\"\r\n\r\nxx\r\n"
            + "--s--\r\n";
        var mail = (await new MimeKitMailParser().ParseAsync(MailMessages.Bytes(raw), CancellationToken.None)).Mail!;
        Assert.Empty(mail.Attachments);
        Assert.Equal(
            new[] { AttachmentRefusalCodes.CalendarIgnored, AttachmentRefusalCodes.TnefNotSupported, AttachmentRefusalCodes.EmbeddedMessage, AttachmentRefusalCodes.SmimeNotSupported },
            mail.RefusedParts.Select(p => p.Code).ToArray());
        Assert.Equal("outer body", mail.BodyText.Trim());
    }
}
