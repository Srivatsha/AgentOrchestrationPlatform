// File: DomainRuleTests.cs
// Tests of the pure Domain rules of email intake: text sanitising (EI-C19), filename sanitising (EI-C26), intake settings rules (EI-C15, EI-C42), filters (EI-C20)
// and the fixed payload (EI-C21), plus the dispatcher's pure backoff rule (QA-N1). Each test names its control id in a comment.

using System.Text.Json;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>QA-N1: pure rules that live beside the domain.</summary>
public sealed class DomainRuleTests
{
    /// <summary>QA-N1 (EI-R02): the dispatcher's backoff after a failed attempt is 30 s, doubled per earlier failure, capped at 15 minutes; a negative or huge count is
    /// clamped, never an overflow.</summary>
    /// <param name="attempts">Failed attempts so far.</param>
    /// <param name="seconds">The expected delay in seconds.</param>
    [Theory]
    [InlineData(-1, 30)]
    [InlineData(0, 30)]
    [InlineData(1, 60)]
    [InlineData(4, 480)]
    [InlineData(5, 900)]
    [InlineData(10, 900)]
    [InlineData(int.MaxValue, 900)]
    public void DispatcherBackoff_DoublesFrom30sCappedAt15Min(int attempts, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), IntakeDispatcherService.Backoff(attempts));
}

/// <summary>EI-C19: header and body sanitising.</summary>
public sealed class MailTextSanitizerTests
{
    /// <summary>EI-C19: bidi overrides and isolates, zero-width characters and controls are removed; CR/LF never survive in a header.</summary>
    /// <param name="input">The input.</param>
    /// <param name="expected">The expected header value.</param>
    [Theory]
    [InlineData("Invoice‮fdp.exe", "Invoicefdp.exe")]
    [InlineData("Pay⁦now⁩", "Paynow")]
    [InlineData("A​B‌C‍D⁠E﻿", "ABCDE")]
    [InlineData("Subject\r\nBcc: victim@example.com", "Subject Bcc: victim@example.com")]
    [InlineData("bell\u0007null\u0000c1\u0085", "bellnullc1")]
    [InlineData("é", "é")]
    public void Theory(string input, string expected)
    {
        Assert.Equal(expected, MailTextSanitizer.Header(input, 500));
    }

    /// <summary>EI-C19: an overlong subject is cut to the cap; lone surrogates (8-bit garbage decoded badly) never throw.</summary>
    [Fact]
    public void Overlong_And_Garbage()
    {
        Assert.Equal(500, MailTextSanitizer.Header(new string('x', 5000), IntakeLimits.MaxSubjectChars).Length);
        Assert.Equal("a�b", MailTextSanitizer.Header("a\uD800b", 10));
    }

    /// <summary>EI-C19: a body keeps line breaks and tabs, folds CR LF, and is cut at 32,000 characters with the truncated flag.</summary>
    [Fact]
    public void BodyCapped()
    {
        var text = MailTextSanitizer.Body("line1\r\nline2\tx‮", out var truncated);
        Assert.Equal("line1\nline2\tx", text);
        Assert.False(truncated);
        var big = MailTextSanitizer.Body(new string('y', 40_000), out truncated);
        Assert.True(truncated);
        Assert.Equal(IntakeLimits.MaxBodyChars, big.Length);
    }
}

/// <summary>EI-C26: filename sanitising.</summary>
public sealed class AttachmentFileNameTests
{
    /// <summary>EI-C26: path parts, reserved names, bidi tricks, reserved characters and empty names.</summary>
    /// <param name="input">The raw name.</param>
    /// <param name="expected">The display name.</param>
    [Theory]
    [InlineData("../../etc/passwd.pdf", "passwd.pdf")]
    [InlineData("..\\..\\windows\\win.ini", "win.ini")]
    [InlineData("CON.pdf", "_CON.pdf")]
    [InlineData("lpt1", "_lpt1")]
    [InlineData("invoice‮fdp.exe", "invoicefdp.exe")]
    [InlineData("a<b>c:d\"e|f?g*h.pdf", "a_b_c_d_e_f_g_h.pdf")]
    [InlineData("report.pdf. . ", "report.pdf")]
    [InlineData("", "attachment-3.pdf")]
    [InlineData("...", "attachment-3.pdf")]
    public void Theory(string input, string expected)
    {
        Assert.Equal(expected, AttachmentFileName.Sanitize(input, 3, "pdf"));
    }

    /// <summary>EI-C26: a 300-character name is cut to 120 keeping its extension.</summary>
    [Fact]
    public void LongName_KeepsExtension()
    {
        var name = AttachmentFileName.Sanitize(new string('n', 300) + ".pdf", 1, null);
        Assert.Equal(AttachmentFileName.MaxLength, name.Length);
        Assert.EndsWith(".pdf", name, StringComparison.Ordinal);
    }
}

/// <summary>EI-C15, EI-C42: intake settings rules.</summary>
public sealed class IntakeRulesTests
{
    private static IntakeSettings Valid() => new("INBOX", IntakeProcessedActions.Keyword, null, null, null, false, 120, 50);

    /// <summary>EI-C15: control, bidi, wildcard, overlong and padded folder names are refused.</summary>
    /// <param name="folder">The folder name.</param>
    [Theory]
    [InlineData("")]
    [InlineData(" INBOX")]
    [InlineData("Inbox/*")]
    [InlineData("Inbox%")]
    [InlineData("In‮box")]
    [InlineData("In\u0000box")]
    public void FolderNameRefusals(string folder)
    {
        Assert.Equal("FOLDER_INVALID", IntakeRules.CheckFolder(folder));
        Assert.Equal("FOLDER_INVALID", IntakeRules.CheckFolder(new string('f', 256)));
        Assert.Null(IntakeRules.CheckFolder("INBOX/Invoices"));
    }

    /// <summary>EI-C42: a poll interval below 60 s is refused at save, and the worker never uses less than the floor.</summary>
    [Fact]
    public void PollIntervalBelowFloor_Refused()
    {
        Assert.Contains(IntakeRules.Check(Valid() with { PollIntervalSeconds = 59 }), p => p.Code == "POLL_INTERVAL_INVALID");
        Assert.Empty(IntakeRules.Check(Valid()));
        Assert.Equal(60, IntakeRules.EffectivePollInterval(5));
    }

    /// <summary>Move needs a distinct valid folder; Keyword carries none; filters are shaped.</summary>
    [Fact]
    public void ProcessedActionAndFilters()
    {
        Assert.Contains(IntakeRules.Check(Valid() with { ProcessedAction = IntakeProcessedActions.Move, MoveFolder = "INBOX" }), p => p.Code == "MOVE_FOLDER_INVALID");
        Assert.Empty(IntakeRules.Check(Valid() with { ProcessedAction = IntakeProcessedActions.Move, MoveFolder = "Processed" }));
        Assert.Contains(IntakeRules.Check(Valid() with { FromFilter = "not an address" }), p => p.Code == "FROM_FILTER_INVALID");
        Assert.Empty(IntakeRules.Check(Valid() with { FromFilter = "@supplier.example" }));
        Assert.Contains(IntakeRules.Check(Valid() with { MaxMessagesPerCycle = 51 }), p => p.Code == "MAX_MESSAGES_INVALID");
    }
}

/// <summary>EI-C20: filter semantics (convenience only).</summary>
public sealed class IntakeFilterTests
{
    /// <summary>EI-C20: from by address or @domain, subject contains (case-insensitive), has attachment; no From never matches a From filter.</summary>
    [Fact]
    public void Semantics()
    {
        var settings = new IntakeSettings("INBOX", IntakeProcessedActions.Keyword, null, "@supplier.example", "invoice", true, 120, 50);
        var mail = Mail("ap@supplier.example", "Your INVOICE 42", withAttachment: true);
        Assert.True(IntakeFilter.Matches(settings, mail));
        Assert.False(IntakeFilter.Matches(settings, mail with { FromAddress = "ap@evil.example" }));
        Assert.False(IntakeFilter.Matches(settings, mail with { FromAddress = null }));
        Assert.False(IntakeFilter.Matches(settings, mail with { Subject = "hello" }));
        Assert.False(IntakeFilter.Matches(settings, Mail("ap@supplier.example", "invoice", withAttachment: false)));
        Assert.True(IntakeFilter.Matches(settings with { FromFilter = "AP@Supplier.Example", HasAttachment = false, SubjectContains = null }, mail));
    }

    /// <summary>Builds a parsed mail.</summary>
    internal static ParsedMail Mail(string? from, string subject, bool withAttachment) => new(
        "<id@x>", from, subject, null, "body", false, false,
        withAttachment ? new[] { new ParsedAttachment("a.pdf", "application/pdf", new byte[] { 1 }, 1) } : Array.Empty<ParsedAttachment>(),
        Array.Empty<RefusedPart>(), Array.Empty<string>());
}

/// <summary>EI-C21: the fixed payload.</summary>
public sealed class IntakePayloadBuilderTests
{
    /// <summary>EI-C21: untrusted:true and source:email are always present.</summary>
    [Fact]
    public void UntrustedFlagAlwaysPresent()
    {
        using var doc = JsonDocument.Parse(Build(SenderAuthentication.Unknown));
        Assert.True(doc.RootElement.GetProperty("untrusted").GetBoolean());
        Assert.Equal("email", doc.RootElement.GetProperty("source").GetString());
    }

    /// <summary>EI-C21: only the FIRST header carrying the trusted authserv-id counts; a forged one below is ignored; no trusted id configured is unknown.</summary>
    [Fact]
    public void ForgedAuthResultsBelowTrustedOne_Ignored()
    {
        var headers = new[]
        {
            "other.example; dmarc=pass",
            "mx.trusted.example; spf=fail smtp.mailfrom=x; dkim=none; dmarc=fail header.from=supplier.example",
            "mx.trusted.example; dmarc=pass; spf=pass; dkim=pass",
        };
        var auth = IntakePayloadBuilder.ReadSenderAuthentication(headers, "mx.trusted.example");
        Assert.Equal("trusted", auth.Status);
        Assert.Equal("fail", auth.Dmarc);
        Assert.Equal("fail", auth.Spf);
        Assert.Equal("none", auth.Dkim);
        Assert.Same(SenderAuthentication.Unknown, IntakePayloadBuilder.ReadSenderAuthentication(headers, null));
        Assert.Same(SenderAuthentication.Unknown, IntakePayloadBuilder.ReadSenderAuthentication(headers, "absent.example"));
    }

    /// <summary>EI-C21: the member set and order are fixed.</summary>
    [Fact]
    public void SchemaFixed()
    {
        using var doc = JsonDocument.Parse(Build(SenderAuthentication.Unknown));
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(
            new[] { "source", "untrusted", "schemaVersion", "intakeId", "messageId", "from", "subject", "receivedAt", "messageIdHeaderSha256", "possibleDuplicate", "senderAuthentication", "bodyText", "bodyTruncated", "bodyFromHtml", "attachments", "refusedAttachments" },
            names);
        Assert.Equal("supplier.example", doc.RootElement.GetProperty("from").GetProperty("domain").GetString());
        Assert.Equal("xn--bcher-kva.example", IntakePayloadBuilder.SenderDomain("a@bücher.example"));
    }

    /// <summary>Builds a payload.</summary>
    private static string Build(SenderAuthentication auth) => IntakePayloadBuilder.Build(
        Guid.NewGuid(), Guid.NewGuid(), IntakeFilterTests.Mail("ap@supplier.example", "Invoice", true), DateTimeOffset.UtcNow, false, auth,
        new[] { new PayloadAttachment(Guid.NewGuid(), "a.pdf", "application/pdf", 1, new string('0', 64)) },
        new[] { new PayloadRefusedAttachment("x.exe", AttachmentRefusalCodes.TypeNotAllowed, 10) });
}
