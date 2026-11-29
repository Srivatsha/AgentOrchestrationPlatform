// File: ConnectionHashes.cs
// The two content hashes of the one-approval flow (connection-wizard.md section 5.5 points 4 and 5, control W18). The SUBMITTER's content and the APPROVER's view are tied
// together by these: the submission records them, the approver echoes both, and the approval recomputes them under the lock, so content that changed between submit and approve
// can never be approved by accident.
//   * ManifestSha256: SHA-256 (lower-case hex) of the manifest that will be in force after approval, as stored text: the owned Draft version's manifest, or the newest Published one
//     when the definition did not change. It is the same hash the definition store writes at publish.
//   * RevisionSha256: SHA-256 of a CANONICAL JSON of the revision content (base URL, credential pair, record cap and the parameters with their properties sorted at every depth),
//     so equal content always hashes equally whatever order the client sent the parameters in.
// Pure functions; no I/O.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>Computes the manifest and revision content hashes.</summary>
public static class ConnectionHashes
{
    /// <summary>SHA-256 of a manifest text as lower-case hex (identical to what the definition store records at publish).</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <returns>64 hex characters.</returns>
    public static string Manifest(string manifestJson) => Hex(Encoding.UTF8.GetBytes(manifestJson));

    /// <summary>SHA-256 of the canonical JSON of a revision's content.</summary>
    /// <param name="content">The revision content (as stored: trimmed base URL, parameters text, credential pair, cap).</param>
    /// <param name="relational">The revision's relational details, or null for a non-relational revision.</param>
    /// <param name="mailbox">The revision's mailbox details (build-email-intake), or null for a non-mailbox revision.</param>
    /// <returns>64 hex characters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Write {baseUrl, cap, parameters, scopeName, targetType} in that fixed order (null pair members as JSON null).
    /// 2. Write the parameters as canonical JSON: properties sorted ordinally at every depth, no whitespace; text that is not JSON is hashed as a string.
    /// 3. Hash the UTF-8 bytes.
    /// </remarks>
    public static string Revision(ConnectionRevisionContent content, RelationalDetailsRecord? relational = null, MailboxDetailsRecord? mailbox = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("baseUrl", (content.BaseUrl ?? string.Empty).Trim());
            writer.WriteNumber("cap", content.MaxRecordsPerCall ?? 1000);
            writer.WritePropertyName("parameters");
            WriteCanonical(writer, string.IsNullOrWhiteSpace(content.ParametersJson) ? "{}" : content.ParametersJson);
            writer.WriteString("scopeName", string.IsNullOrWhiteSpace(content.CredentialScopeName) ? null : content.CredentialScopeName.Trim());
            writer.WriteString("targetType", string.IsNullOrWhiteSpace(content.CredentialTargetType) ? null : content.CredentialTargetType.Trim());
            if (relational is not null)
            {
                // build-connection-wizard part B (part A deviation 10): the relational details are revision content, so the approver's hash covers the server, port, database, encryption and cost guard.
                // The members are written in ordinal name order, like the canonical parameters; a non-relational revision hashes exactly as before (this block is absent).
                writer.WritePropertyName("relational");
                writer.WriteStartObject();
                writer.WriteNumber("costGuardLimit", relational.CostGuardLimit ?? 0);
                writer.WriteString("costGuardMode", relational.CostGuardMode);
                writer.WriteString("database", relational.Database);
                writer.WriteString("encryptMode", relational.EncryptMode);
                writer.WriteNumber("port", relational.Port);
                writer.WriteBoolean("readIntent", relational.ReadIntent);
                writer.WriteString("server", relational.Server);
                writer.WriteBoolean("trustServerCertificate", relational.TrustServerCertificate);
                writer.WriteEndObject();
            }

            if (mailbox is not null)
            {
                // build-email-intake: the mailbox details are revision content too, so the approver's hash covers the protocol, server, port, security and Graph mailbox.
                // Ordinal name order; a revision without mailbox details hashes exactly as before (this block is absent).
                writer.WritePropertyName("mailbox");
                writer.WriteStartObject();
                writer.WriteString("mailboxAddress", mailbox.MailboxAddress);
                writer.WriteNumber("port", mailbox.Port);
                writer.WriteString("protocol", mailbox.Protocol);
                writer.WriteString("security", mailbox.Security);
                writer.WriteString("server", mailbox.Server);
                if (mailbox.Send is { } send)
                {
                    // build-send-email-step: the SMTP destination and the Send as address are revision content, so the approver's hash covers them. The member is absent for a connection that cannot
                    // send, so a revision without send details hashes exactly as before. Ordinal name order.
                    writer.WritePropertyName("send");
                    writer.WriteStartObject();
                    writer.WriteString("sendAs", send.SendAs);
                    writer.WriteString("smtpSecurity", send.SmtpSecurity);
                    writer.WriteNumber("smtpPort", send.SmtpPort);
                    writer.WriteString("smtpServer", send.SmtpServer);
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return Hex(stream.ToArray());
    }

    /// <summary>The revision content of a stored revision record.</summary>
    /// <param name="revision">The record.</param>
    /// <returns>The content the hash is computed over.</returns>
    public static ConnectionRevisionContent ContentOf(ConnectionRevisionRecord revision) =>
        new(revision.BaseUrl, revision.ParametersJson, revision.CredentialTargetType, revision.CredentialScopeName, revision.MaxRecordsPerCall);

    /// <summary>Writes JSON text in canonical form (sorted object keys, no whitespace); text that is not JSON is written as one string.</summary>
    private static void WriteCanonical(Utf8JsonWriter writer, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
            WriteElement(writer, document.RootElement);
        }
        catch (JsonException)
        {
            writer.WriteStringValue(json);
        }
    }

    /// <summary>Writes one JSON element canonically: objects with their properties sorted by ordinal name, arrays in order, scalars as they are.</summary>
    private static void WriteElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteElement(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteElement(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>The lower-case hexadecimal SHA-256 of the bytes (64 characters).</summary>
    private static string Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
