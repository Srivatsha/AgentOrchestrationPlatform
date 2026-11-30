// File: SendEmailRulesTests.cs
// Unit tests of the pure rules of the "Send email" step (build-send-email-step): address validation, header and subject rules, the technical recipient bound, the hand-written HTML allow-list
// sanitiser, the plain-text alternative, the attachment bound and name, and the SMTP details rules. No I/O.

using AgentPlatform.EmailIntake.Domain;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Address, header and bound rules.</summary>
public sealed class OutgoingMailRulesTests
{
    /// <summary>Builds a send draft with the given fields (valid defaults).</summary>
    /// <param name="to">The to.</param>
    /// <param name="cc">The cc.</param>
    /// <param name="bcc">The bcc.</param>
    /// <param name="replyTo">The reply to.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="body">The body.</param>
    /// <param name="format">The format.</param>
    /// <returns>The draft.</returns>
    private static OutgoingMailDraft Draft(string? to = "ap@example.com", string? cc = null, string? bcc = null, string? replyTo = null, string? subject = "Hello", string? body = "Body", string? format = null) =>
        new("noreply@corp.example", to, cc, bcc, replyTo, subject, body, format);

    /// <summary>Plain addresses are accepted.</summary>
    [Theory]
    [InlineData("a@b.co")]
    [InlineData("first.last+tag@sub.example.org")]
    [InlineData("o'brien@example.com")]
    [InlineData("x_y-z@my-host.example.com")]
    [InlineData("bounce=user@example.com")]
    public void ValidAddresses_AreAccepted(string address) => Assert.True(OutgoingMailRules.IsValidAddress(address));

    /// <summary>Anything that is not one plain mailbox is refused.</summary>
    [Theory]
    [InlineData("a@b")]
    [InlineData("a b@example.com")]
    [InlineData("<a@example.com>")]
    [InlineData("Name <a@example.com>")]
    [InlineData("\"a\"@example.com")]
    [InlineData("a@example.com,b@example.com")]
    [InlineData("a@@example.com")]
    [InlineData("a..b@example.com")]
    [InlineData(".a@example.com")]
    [InlineData("a@-bad.example.com")]
    [InlineData("a@exa_mple.com")]
    [InlineData("a@[127.0.0.1]")]
    [InlineData("ä@example.com")]
    [InlineData("a@example.com (comment)")]
    [InlineData("")]
    [InlineData("a|b@example.com")]
    [InlineData("a`b@example.com")]
    [InlineData("a$b@example.com")]
    [InlineData("a{b}@example.com")]
    [InlineData("a/b@example.com")]
    [InlineData("a%b@example.com")]
    [InlineData("a!b@example.com")]
    public void InvalidAddresses_AreRefused(string address) => Assert.False(OutgoingMailRules.IsValidAddress(address));

    /// <summary>A line break or another control character in any address field, or in the subject, is refused as HEADER_INVALID and the message is never composed.</summary>
    [Theory]
    [InlineData("To")]
    [InlineData("Cc")]
    [InlineData("Bcc")]
    [InlineData("ReplyTo")]
    [InlineData("Subject")]
    public void CrLfInAnyHeaderField_IsRejected(string field)
    {
        const string injected = "a@example.com\r\nBcc: evil@example.net";
        var draft = field switch
        {
            "To" => Draft(to: injected),
            "Cc" => Draft(cc: injected),
            "Bcc" => Draft(bcc: injected),
            "ReplyTo" => Draft(replyTo: injected),
            _ => Draft(subject: "Hi\r\nBcc: evil@example.net"),
        };
        Assert.False(OutgoingMailComposer.TryCompose(draft, null, out var mail, out var problem));
        Assert.Null(mail);
        Assert.Equal(OutgoingMailCodes.HeaderInvalid, problem!.Code);
        Assert.DoesNotContain("evil", problem.Message, StringComparison.Ordinal);
    }

    /// <summary>Other control characters (LF alone, CR alone, NUL, TAB) are refused the same way.</summary>
    [Theory]
    [InlineData("Hi\nthere")]
    [InlineData("Hi\rthere")]
    [InlineData("Hi\0there")]
    [InlineData("Hi\tthere")]
    [InlineData("Hi\u2028there")]
    public void OtherControlCharacters_AreRejectedInTheSubject(string subject)
    {
        Assert.False(OutgoingMailComposer.TryCompose(Draft(subject: subject), null, out _, out var problem));
        Assert.Equal(OutgoingMailCodes.HeaderInvalid, problem!.Code);
    }

    /// <summary>The list is split on ';' only, empty items are ignored and each item is checked.</summary>
    [Fact]
    public void List_IsSplitOnSemicolons()
    {
        Assert.True(OutgoingMailRules.TryParseList("a@example.com; b@example.com ;; c@example.com;", "To", out var list, out var problem));
        Assert.Null(problem);
        Assert.Equal(new[] { "a@example.com", "b@example.com", "c@example.com" }, list);
        Assert.False(OutgoingMailRules.TryParseList("a@example.com; not-an-address", "To", out _, out problem));
        Assert.Equal(OutgoingMailCodes.AddressInvalid, problem!.Code);
        Assert.Contains("number 2", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not-an-address", problem.Message, StringComparison.Ordinal);
    }

    /// <summary>The technical bound: 100 addresses in To, Cc and Bcc together are fine, 101 are refused, and there is no other cap.</summary>
    [Fact]
    public void HundredRecipientsInTotal_IsTheOnlyBound()
    {
        string Many(int from, int count) => string.Join(';', Enumerable.Range(from, count).Select(i => $"user{i}@example.com"));
        Assert.True(OutgoingMailComposer.TryCompose(Draft(to: Many(0, 60), cc: Many(60, 30), bcc: Many(90, 10)), null, out var mail, out _));
        Assert.Equal(100, mail!.RecipientCount);
        Assert.False(OutgoingMailComposer.TryCompose(Draft(to: Many(0, 60), cc: Many(60, 30), bcc: Many(90, 11)), null, out _, out var problem));
        Assert.Equal(OutgoingMailCodes.RecipientCount, problem!.Code);
        Assert.Contains("101", problem.Message, StringComparison.Ordinal);
    }

    /// <summary>Without a To address the message is refused; Reply-To takes exactly one address.</summary>
    [Fact]
    public void NoRecipient_AndTwoReplyTo_AreRefused()
    {
        Assert.False(OutgoingMailComposer.TryCompose(Draft(to: " ; "), null, out _, out var problem));
        Assert.Equal(OutgoingMailCodes.RecipientCount, problem!.Code);
        Assert.False(OutgoingMailComposer.TryCompose(Draft(replyTo: "a@example.com;b@example.com"), null, out _, out problem));
        Assert.Equal(OutgoingMailCodes.AddressInvalid, problem!.Code);
    }

    /// <summary>The subject is at most 998 characters and not empty.</summary>
    [Fact]
    public void Subject_Bound()
    {
        Assert.True(OutgoingMailComposer.TryCompose(Draft(subject: new string('s', 998)), null, out _, out _));
        Assert.False(OutgoingMailComposer.TryCompose(Draft(subject: new string('s', 999)), null, out _, out var problem));
        Assert.Equal(OutgoingMailCodes.SubjectInvalid, problem!.Code);
        Assert.False(OutgoingMailComposer.TryCompose(Draft(subject: "  "), null, out _, out problem));
        Assert.Equal(OutgoingMailCodes.SubjectInvalid, problem!.Code);
    }

    /// <summary>The format must be plain or html.</summary>
    [Fact]
    public void Format_MustBePlainOrHtml()
    {
        Assert.False(OutgoingMailComposer.TryCompose(Draft(format: "rtf"), null, out _, out var problem));
        Assert.Equal(OutgoingMailCodes.BodyInvalid, problem!.Code);
        Assert.True(OutgoingMailComposer.TryCompose(Draft(format: "HTML", body: "<p>x</p>"), null, out var mail, out _));
        Assert.NotNull(mail!.HtmlBody);
    }

    /// <summary>An attachment of exactly 10 MB is accepted, one byte more is refused, and the name is sanitised.</summary>
    [Fact]
    public void Attachment_SizeBound_AndName()
    {
        var ok = new OutgoingAttachment("..\\..\\secret\\re\"port;1.csv", "text/csv; charset=utf-8", new byte[10 * 1024 * 1024]);
        Assert.True(OutgoingMailComposer.TryCompose(Draft(), ok, out var mail, out _));
        Assert.Equal("text/csv", mail!.Attachment!.ContentType);
        Assert.DoesNotContain("/", mail.Attachment.FileName, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", mail.Attachment.FileName, StringComparison.Ordinal);
        Assert.DoesNotContain("\"", mail.Attachment.FileName, StringComparison.Ordinal);
        Assert.DoesNotContain(";", mail.Attachment.FileName, StringComparison.Ordinal);
        Assert.DoesNotContain("..", mail.Attachment.FileName, StringComparison.Ordinal);

        var tooBig = new OutgoingAttachment("big.csv", "text/csv", new byte[(10 * 1024 * 1024) + 1]);
        Assert.False(OutgoingMailComposer.TryCompose(Draft(), tooBig, out _, out var problem));
        Assert.Equal(OutgoingMailCodes.AttachmentTooLarge, problem!.Code);
    }

    /// <summary>A plain message sends the text only; an HTML message always carries a plain-text alternative.</summary>
    [Fact]
    public void PlainAlternative_IsAlwaysGeneratedForHtml()
    {
        Assert.True(OutgoingMailComposer.TryCompose(Draft(body: "Line1\r\nLine2"), null, out var plain, out _));
        Assert.Null(plain!.HtmlBody);
        Assert.Equal("Line1\nLine2", plain.TextBody);
        Assert.True(OutgoingMailComposer.TryCompose(Draft(format: "html", body: "<p>Hello <b>world</b></p><p>See <a href=\"https://example.com/x\">the page</a></p>"), null, out var html, out _));
        Assert.Contains("Hello world", html!.TextBody, StringComparison.Ordinal);
        Assert.Contains("the page (https://example.com/x)", html.TextBody, StringComparison.Ordinal);
    }

    /// <summary>The From address of the connection must itself be valid.</summary>
    [Fact]
    public void FromAddress_MustBeValid() =>
        Assert.False(OutgoingMailComposer.TryCompose(Draft() with { From = "x\r\ny@example.com" }, null, out _, out _));
}

/// <summary>The hand-written HTML allow-list.</summary>
public sealed class MailHtmlSanitizerTests
{
    /// <summary>Script, style and every dangerous element disappear with their content.</summary>
    [Theory]
    [InlineData("<p>a</p><script>alert(1)</script><p>b</p>ok", "alert")]
    [InlineData("<SCRIPT SRC=//evil.example/x.js></SCRIPT>ok", "evil")]
    [InlineData("<style>body{background:url(javascript:1)}</style>ok", "background")]
    [InlineData("<iframe src=\"https://evil.example\">fallback</iframe>ok", "evil")]
    [InlineData("<object data=x>fallback</object>ok", "fallback")]
    [InlineData("<form action=https://evil.example><input name=p></form>ok", "evil")]
    [InlineData("<svg onload=alert(1)><script>1</script></svg>ok", "alert")]
    [InlineData("<math><mi>x</mi></math>ok", "<math")]
    [InlineData("<embed src=x>ok", "embed")]
    [InlineData("<link rel=stylesheet href=https://evil.example>ok", "evil")]
    [InlineData("<meta http-equiv=refresh content=0;url=https://evil.example>ok", "evil")]
    public void DangerousElements_AreRemoved(string input, string mustNotContain)
    {
        var output = MailHtmlSanitizer.Sanitize(input);
        Assert.DoesNotContain(mustNotContain, output, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("ok", output, StringComparison.Ordinal);
    }

    /// <summary>Event handlers, style, class and id attributes never survive; the allowed tag does.</summary>
    [Fact]
    public void Attributes_AreDropped()
    {
        var output = MailHtmlSanitizer.Sanitize("<p onclick=\"alert(1)\" style=\"x\" class=c id=i onmouseover=bad>hi</p><b onload='x'>b</b><img src=x onerror=alert(1)>");
        Assert.Equal("<p>hi</p><b>b</b>", output);
    }

    /// <summary>Links keep only http, https and mailto; javascript:, data:, vbscript:, file: and relative links lose the href but keep the text.</summary>
    [Theory]
    [InlineData("https://example.com/a?b=1&c=2", true)]
    [InlineData("http://example.com", true)]
    [InlineData("mailto:ap@example.com", true)]
    [InlineData("HTTPS://EXAMPLE.COM", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("JaVaScRiPt:alert(1)", false)]
    [InlineData(" java\tscript:alert(1)", false)]
    [InlineData("&#106;avascript:alert(1)", false)]
    [InlineData("data:text/html;base64,PHNjcmlwdD4=", false)]
    [InlineData("vbscript:msgbox(1)", false)]
    [InlineData("file:///c:/windows/win.ini", false)]
    [InlineData("/relative/path", false)]
    [InlineData("//evil.example/x", false)]
    public void Links_AllowListOfSchemes(string href, bool kept)
    {
        var output = MailHtmlSanitizer.Sanitize($"<a href=\"{href}\" target=_blank>click</a>");
        Assert.Contains("click", output, StringComparison.Ordinal);
        Assert.Equal(kept, output.Contains("href=", StringComparison.Ordinal));
        Assert.DoesNotContain("target", output, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", output, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A quote inside an href cannot break out of the attribute.</summary>
    [Fact]
    public void HrefWithQuote_IsRefused()
    {
        var output = MailHtmlSanitizer.Sanitize("<a href='https://example.com/\" onmouseover=\"alert(1)'>x</a>");
        Assert.DoesNotContain("onmouseover", output, StringComparison.Ordinal);
        Assert.DoesNotContain("href", output, StringComparison.Ordinal);
    }

    /// <summary>Comments, doctype, CDATA and conditional comments are removed; a text '&lt;' is encoded; an unterminated tag removes the rest.</summary>
    [Fact]
    public void Comments_Text_AndBrokenTags()
    {
        Assert.Equal("ab", MailHtmlSanitizer.Sanitize("a<!-- hidden <script> -->b"));
        Assert.Equal("ab", MailHtmlSanitizer.Sanitize("<!DOCTYPE html>a<![CDATA[x]]>b"));
        Assert.Equal("a &lt; b &amp; c &gt; d", MailHtmlSanitizer.Sanitize("a < b & c > d"));
        Assert.Equal("fine", MailHtmlSanitizer.Sanitize("fine<a href=\"https://example.com"));
        Assert.Equal("a&amp;b &amp; &copy; &#169;", MailHtmlSanitizer.Sanitize("a&b &amp; &copy; &#169;"));
    }

    /// <summary>Tags are re-balanced: an unmatched end tag is dropped and open tags are closed.</summary>
    [Fact]
    public void Tags_AreRebalanced()
    {
        Assert.Equal("<p><b>x</b></p>", MailHtmlSanitizer.Sanitize("<p><b>x</p></i>"));
        Assert.Equal("<ul><li>a</li></ul>", MailHtmlSanitizer.Sanitize("<ul><li>a"));
        Assert.Equal("a<br>b<hr>", MailHtmlSanitizer.Sanitize("a<br/>b<hr>"));
    }

    /// <summary>Nesting is bounded so a hostile template cannot build a pathological document.</summary>
    [Fact]
    public void Nesting_IsBounded()
    {
        var input = string.Concat(Enumerable.Repeat("<div>", 500)) + "x";
        var output = MailHtmlSanitizer.Sanitize(input);
        Assert.Equal(64, output.Split("<div>").Length - 1);
        Assert.Equal(64, output.Split("</div>").Length - 1);
    }

    /// <summary>The plain-text alternative turns blocks into lines, links into "text (url)" and decodes entities.</summary>
    [Fact]
    public void PlainText_Alternative()
    {
        var html = MailHtmlSanitizer.Sanitize("<h1>Title</h1><p>One &amp; two</p><ul><li>a</li><li>b</li></ul><p>Go <a href=\"https://example.com/?a=1&b=2\">here</a></p><table><tr><td>x</td><td>y</td></tr></table>");
        var text = MailHtmlSanitizer.ToPlainText(html);
        Assert.Contains("Title", text, StringComparison.Ordinal);
        Assert.Contains("One & two", text, StringComparison.Ordinal);
        Assert.Contains("- a", text, StringComparison.Ordinal);
        Assert.Contains("here (https://example.com/?a=1&b=2)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<", text, StringComparison.Ordinal);
    }

    /// <summary>Empty and null input is empty.</summary>
    [Fact]
    public void Empty_IsEmpty()
    {
        Assert.Equal(string.Empty, MailHtmlSanitizer.Sanitize(null));
        Assert.Equal(string.Empty, MailHtmlSanitizer.Sanitize(string.Empty));
    }
}

/// <summary>The SMTP send details rules.</summary>
public sealed class SmtpDetailsRulesTests
{
    /// <summary>587 is STARTTLS by default and 465 is implicit TLS by default; the values are normalised.</summary>
    [Fact]
    public void Defaults_FollowThePort()
    {
        var (a, problems) = SmtpDetailsRules.Check(" smtp.example.com ", null, null, " ap@example.com ");
        Assert.Empty(problems);
        Assert.Equal(new SmtpDetailsValue("smtp.example.com", 587, "startTls", "ap@example.com"), a);
        var (b, _) = SmtpDetailsRules.Check("smtp.example.com", 465, null, "ap@example.com");
        Assert.Equal("implicitTls", b!.Security);
    }

    /// <summary>"none" is only valid on port 25.</summary>
    [Fact]
    public void NoSecurity_OnlyOnPort25()
    {
        Assert.NotNull(SmtpDetailsRules.Check("smtp.example.com", 25, "none", "ap@example.com").Value);
        var (value, problems) = SmtpDetailsRules.Check("smtp.example.com", 587, "none", "ap@example.com");
        Assert.Null(value);
        Assert.Contains(problems, p => p.Code == "SECURITY_INVALID");
    }

    /// <summary>Bad server, port, security and Send as each report their own code and field, never the value.</summary>
    [Fact]
    public void Problems_AreCoded()
    {
        var (value, problems) = SmtpDetailsRules.Check("bad host/x", 70000, "plaintext", "not an address");
        Assert.Null(value);
        Assert.Equal(new[] { "SERVER_INVALID", "PORT_INVALID", "SECURITY_INVALID", "SEND_AS_INVALID" }, problems.Select(p => p.Code));
        Assert.Equal(new[] { "smtpServer", "smtpPort", "smtpSecurity", "sendAs" }, problems.Select(p => p.Field));
    }
}
