// File: CredentialLoginAuditEventTypes.cs
// The audit event types of "logins by name" (build-browser-connection-wizard A4; docs/audit.md section 6; threat note credential-logins.md):
//   credentials.login.stored     a login was added for a Browser, SQL Server or Mailbox connection (POST /api/v1/credential-logins).
//   credentials.login.replaced   the login of a Credential asset was replaced (PUT /api/v1/credential-logins/{assetId}).
// Each is Granted (required, written BEFORE anything is stored: no audit row, nothing stored, 503), Denied with a fixed reason code for a refusal, or Error with a fixed code for a
// failure after the Granted row. The attribute list is CLOSED: the target type (Browser, Relational or Mailbox), the derived scope name, the Credential asset id, (replace only, SE-L01) activeConnectionCount, a count of connections with an Active revision or an approved project link on the login, and (SE-P12, build-project-connections) projectId, the project a login was added for or replaced in. There is
// deliberately NO attribute for a username, a password, a connection name, a login name, a vault path or a secret name, and the audited pipeline never reads a request body, so
// none of them can be recorded. Registered by the Platform API host (Program.cs).

using AgentPlatform.Audit.Domain;

namespace AgentPlatform.WebApiGateway.Api.Audit;

/// <summary>The login audit event type names and their allow-lists.</summary>
public sealed class CredentialLoginAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category of both events.</summary>
    public const string Category = "credentials";

    /// <summary>A login was added.</summary>
    public const string Stored = "credentials.login.stored";

    /// <summary>A login was replaced.</summary>
    public const string Replaced = "credentials.login.replaced";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        Define(Stored),
        Define(Replaced),
    };

    /// <summary>Defines one event type with the closed attribute list.</summary>
    /// <param name="name">The event type name.</param>
    /// <returns>The definition.</returns>
    private static AuditEventTypeDefinition Define(string name) => AuditEventTypeDefinition.Of(
        name,
        Category,
        AuditAttributeSpec.Text("targetType", 50, loggable: true),
        AuditAttributeSpec.Text("scopeName", 40, loggable: true),
        AuditAttributeSpec.Identifier("assetId", loggable: true),
        AuditAttributeSpec.Integer("activeConnectionCount", loggable: true),
        AuditAttributeSpec.Identifier("projectId", loggable: true));
}
