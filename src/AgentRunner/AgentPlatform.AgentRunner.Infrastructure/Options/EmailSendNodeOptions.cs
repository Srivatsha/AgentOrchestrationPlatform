// File: EmailSendNodeOptions.cs
// Strongly-typed view over an "email.send" GraphNode's Properties bag (build-send-email-step). Property names are exactly the ones the Runner reads:
//   ConnectionId (required, configuration: the mailbox connection to send from, saved as its id), To (required), Subject (required), Body, Attachment (an artifact id, optional), Cc, Bcc, ReplyTo,
//   Format (plain or html; plain by default) and ContinueOnFailure (the shared step 15 option: "Continue and record the error").
// To, Cc, Bcc, ReplyTo, Subject, Body and Attachment arrive with their bindings already resolved by the orchestrator (an HTML Body has its inserted values HTML-encoded). ConnectionId and Format
// are configuration and never bindable. The tenant, run and project are never read from the properties. Nothing here validates an address: OutgoingMailComposer does that.

using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>The configuration of one email.send node.</summary>
public sealed class EmailSendNodeOptions
{
    /// <summary>The mailbox connection the message is sent from, or null when the property is missing or not one GUID.</summary>
    public Guid? ConnectionId { get; init; }

    /// <summary>The To list (addresses separated by ';').</summary>
    public string? To { get; init; }

    /// <summary>The Cc list.</summary>
    public string? Cc { get; init; }

    /// <summary>The Bcc list.</summary>
    public string? Bcc { get; init; }

    /// <summary>The Reply-To address.</summary>
    public string? ReplyTo { get; init; }

    /// <summary>The subject.</summary>
    public string? Subject { get; init; }

    /// <summary>The message text or HTML.</summary>
    public string? Body { get; init; }

    /// <summary>The attachment: an artifact id (optionally prefixed "artifact:"), or null for none.</summary>
    public string? Attachment { get; init; }

    /// <summary>plain or html.</summary>
    public string Format { get; init; } = OutgoingMailComposer.FormatPlain;

    /// <summary>The plain messages of a bad configuration; empty when valid.</summary>
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    /// <summary>Reads the options from a node's properties.</summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <returns>The options with their plain error messages.</returns>
    /// <remarks>
    /// Steps:
    /// 1. ConnectionId must be one GUID (format D); To and Subject must be present (blank is an error); Format must be plain or html when given.
    /// 2. Everything else is read as text; blank means absent.
    /// </remarks>
    public static EmailSendNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        var errors = new List<string>();
        string? Text(string key) => properties.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

        Guid? connectionId = null;
        if (Text("ConnectionId") is { } rawConnection && Guid.TryParseExact(rawConnection.Trim(), "D", out var parsed) && parsed != Guid.Empty)
        {
            connectionId = parsed;
        }
        else
        {
            errors.Add("Choose the mailbox connection to send from.");
        }

        if (Text("To") is null)
        {
            errors.Add("The message needs at least one To address.");
        }

        if (Text("Subject") is null)
        {
            errors.Add("The message needs a subject.");
        }

        var format = (Text("Format") ?? OutgoingMailComposer.FormatPlain).Trim().ToLowerInvariant();
        if (format is not (OutgoingMailComposer.FormatPlain or OutgoingMailComposer.FormatHtml))
        {
            errors.Add("Format must be plain or html.");
            format = OutgoingMailComposer.FormatPlain;
        }

        return new EmailSendNodeOptions
        {
            ConnectionId = connectionId,
            To = Text("To"),
            Cc = Text("Cc"),
            Bcc = Text("Bcc"),
            ReplyTo = Text("ReplyTo"),
            Subject = Text("Subject"),
            Body = properties.TryGetValue("Body", out var body) ? body : null,
            Attachment = Text("Attachment"),
            Format = format,
            Errors = errors,
        };
    }
}
