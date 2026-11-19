// File: IntakePayloadBuilder.cs
// The payload of the queue item or run created from one message (control EI-C21). The schema is FIXED (schemaVersion 1) and always carries "untrusted": true and
// "source": "email" (as ReadDocumentRuntime marks document text): later agent steps must treat every member as data, never as instructions (Q4: the flag is a
// label until the harness enforces it). Sender authentication is DATA, never a decision: it is read only from the FIRST Authentication-Results header whose
// authserv-id equals EmailIntake:TrustedAuthServId (headers added by the receiving server sit on top; forged ones below are ignored); otherwise "unknown".
// SenderDomain gives the A-label (punycode) domain of an address, the only sender fact the audit trail and logs may hold (EI-C43, EI-C44).

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.EmailIntake.Domain;

/// <summary>One stored attachment as the payload lists it.</summary>
/// <param name="ArtifactId">The artifact id.</param>
/// <param name="FileName">The sanitised display name.</param>
/// <param name="ContentType">The canonical sniffed type.</param>
/// <param name="SizeBytes">The size.</param>
/// <param name="Sha256">The SHA-256 of the plaintext (hex, lower case).</param>
public sealed record PayloadAttachment(Guid ArtifactId, string FileName, string ContentType, long SizeBytes, string Sha256);

/// <summary>One refused attachment as the payload lists it.</summary>
/// <param name="FileName">The sanitised display name.</param>
/// <param name="Reason">The refusal code.</param>
/// <param name="SizeBytes">The size (or lower bound).</param>
public sealed record PayloadRefusedAttachment(string FileName, string Reason, long SizeBytes);

/// <summary>The sender authentication verdicts of the trusted receiving server, as data.</summary>
/// <param name="Status">trusted (a trusted header was found) or unknown.</param>
/// <param name="Dmarc">The dmarc result, or null.</param>
/// <param name="Spf">The spf result, or null.</param>
/// <param name="Dkim">The dkim result, or null.</param>
public sealed record SenderAuthentication(string Status, string? Dmarc, string? Spf, string? Dkim)
{
    /// <summary>No trusted header.</summary>
    public static readonly SenderAuthentication Unknown = new("unknown", null, null, null);
}

/// <summary>Builds the fixed payload.</summary>
public static class IntakePayloadBuilder
{
    /// <summary>The payload schema version.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Reads the trusted Authentication-Results header.</summary>
    /// <param name="headers">The header values, top first.</param>
    /// <param name="trustedAuthServId">The configured authserv-id, or null (then always unknown).</param>
    /// <returns>The verdicts, or Unknown.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No trusted id configured: Unknown.
    /// 2. Walk top-down; the authserv-id is the text before the first ';' (an optional version after a space is ignored). The FIRST header whose id equals the
    ///    trusted id (case-insensitive) is used; every other header, including forged ones carrying the same id further down, is ignored.
    /// 3. In that header, read method=result for dmarc, spf and dkim (first occurrence each; results are lower-case letters only, at most 20 characters).
    /// </remarks>
    public static SenderAuthentication ReadSenderAuthentication(IReadOnlyList<string> headers, string? trustedAuthServId)
    {
        if (string.IsNullOrWhiteSpace(trustedAuthServId))
        {
            return SenderAuthentication.Unknown;
        }

        foreach (var header in headers)
        {
            var semicolon = header.IndexOf(';');
            var id = (semicolon < 0 ? header : header[..semicolon]).Trim();
            var space = id.IndexOfAny(new[] { ' ', '\t' });
            if (space > 0)
            {
                id = id[..space];
            }

            if (!string.Equals(id, trustedAuthServId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rest = semicolon < 0 ? string.Empty : header[(semicolon + 1)..];
            return new SenderAuthentication("trusted", Result(rest, "dmarc"), Result(rest, "spf"), Result(rest, "dkim"));
        }

        return SenderAuthentication.Unknown;
    }

    /// <summary>The A-label domain of an address, lower case; "invalid" when it cannot be converted; null for no address.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The domain.</returns>
    public static string? SenderDomain(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return null;
        }

        var at = address.LastIndexOf('@');
        if (at < 0 || at == address.Length - 1)
        {
            return "invalid";
        }

        try
        {
            var ascii = new IdnMapping().GetAscii(address[(at + 1)..].Trim().TrimEnd('.')).ToLowerInvariant();
            return ascii.Length is > 0 and <= 253 ? ascii : "invalid";
        }
        catch (ArgumentException)
        {
            return "invalid";
        }
    }

    /// <summary>The SHA-256 (hex, lower case) of a text in UTF-8, or null for null.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The digest.</returns>
    public static string? Sha256Hex(string? text) => text is null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Builds the payload JSON.</summary>
    /// <param name="intakeId">The intake.</param>
    /// <param name="messageId">The intake message row id.</param>
    /// <param name="mail">The parsed message.</param>
    /// <param name="receivedAt">When the server received it (the internal date), or null.</param>
    /// <param name="possibleDuplicate">True when another message of the intake had the same Message-ID (EI-C31).</param>
    /// <param name="senderAuthentication">The sender authentication data.</param>
    /// <param name="attachments">The stored attachments.</param>
    /// <param name="refused">The refused attachments.</param>
    /// <returns>The JSON text.</returns>
    /// <remarks>Steps: write the fixed members in a fixed order with Utf8JsonWriter (strings escaped by the writer; nothing is concatenated).</remarks>
    public static string Build(
        Guid intakeId, Guid messageId, ParsedMail mail, DateTimeOffset? receivedAt, bool possibleDuplicate, SenderAuthentication senderAuthentication,
        IReadOnlyList<PayloadAttachment> attachments, IReadOnlyList<PayloadRefusedAttachment> refused)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("source", "email");
            writer.WriteBoolean("untrusted", true);
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("intakeId", intakeId);
            writer.WriteString("messageId", messageId);
            writer.WriteStartObject("from");
            WriteNullable(writer, "address", mail.FromAddress);
            WriteNullable(writer, "domain", SenderDomain(mail.FromAddress));
            writer.WriteEndObject();
            writer.WriteString("subject", mail.Subject);
            if (receivedAt is { } received)
            {
                writer.WriteString("receivedAt", received.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            }
            else
            {
                writer.WriteNull("receivedAt");
            }

            WriteNullable(writer, "messageIdHeaderSha256", Sha256Hex(mail.MessageIdHeader));
            writer.WriteBoolean("possibleDuplicate", possibleDuplicate);
            writer.WriteStartObject("senderAuthentication");
            writer.WriteString("status", senderAuthentication.Status);
            WriteNullable(writer, "dmarc", senderAuthentication.Dmarc);
            WriteNullable(writer, "spf", senderAuthentication.Spf);
            WriteNullable(writer, "dkim", senderAuthentication.Dkim);
            writer.WriteEndObject();
            writer.WriteString("bodyText", mail.BodyText);
            writer.WriteBoolean("bodyTruncated", mail.BodyTruncated);
            writer.WriteBoolean("bodyFromHtml", mail.BodyFromHtml);
            writer.WriteStartArray("attachments");
            foreach (var a in attachments)
            {
                writer.WriteStartObject();
                writer.WriteString("artifactId", a.ArtifactId);
                writer.WriteString("fileName", a.FileName);
                writer.WriteString("contentType", a.ContentType);
                writer.WriteNumber("sizeBytes", a.SizeBytes);
                writer.WriteString("sha256", a.Sha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("refusedAttachments");
            foreach (var r in refused)
            {
                writer.WriteStartObject();
                writer.WriteString("fileName", r.FileName);
                writer.WriteString("reason", r.Reason);
                writer.WriteNumber("sizeBytes", r.SizeBytes);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Writes a string or null.</summary>
    private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    /// <summary>Reads method=result from an Authentication-Results body.</summary>
    /// <param name="body">The text after the authserv-id.</param>
    /// <param name="method">The method name.</param>
    /// <returns>The result word, or null.</returns>
    private static string? Result(string body, string method)
    {
        foreach (var clause in body.Split(';'))
        {
            var trimmed = clause.TrimStart();
            if (!trimmed.StartsWith(method + "=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = new string(trimmed[(method.Length + 1)..].TakeWhile(char.IsAsciiLetter).Take(20).ToArray()).ToLowerInvariant();
            return value.Length == 0 ? null : value;
        }

        return null;
    }
}
