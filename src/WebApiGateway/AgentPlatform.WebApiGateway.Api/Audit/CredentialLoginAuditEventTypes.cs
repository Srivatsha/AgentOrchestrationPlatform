// File: CredentialLoginAuditEventTypes.cs
// The audit event types of "logins by name" (build-browser-connection-wizard A4; docs/audit.md section 6; threat note credential-logins.md; revision 3 of build-project-connections):
//   credentials.login.created              a login was CREATED for a Browser, SQL Server or Mailbox connection (POST /api/v1/credential-logins): a scope row and a Credential asset with a kind; NOTHING is
//                                          written to the vault. Attributes: targetType, scopeName, assetId, kind, projectId (the tenant and the user are the record's own columns).
//   credentials.login.vault-check-requested  a person asked whether a login is in the vault (POST /api/v1/credential-logins/{assetId}/vault-check). Granted (required) or Denied.
//   credentials.login.stored     RETIRED (revision 3): a login was added with a value written to the vault. Stays registered so old rows read.
//   credentials.login.replaced   RETIRED (revision 3): the login of a Credential asset was replaced. Stays registered so old rows read.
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

    /// <summary>A login was created (revision 3): no vault write.</summary>
    public const string Created = "credentials.login.created";

    /// <summary>A vault check was requested (revision 3).</summary>
    public const string VaultCheckRequested = "credentials.login.vault-check-requested";

    /// <summary>A login was added (retired by revision 3; old rows only).</summary>
    public const string Stored = "credentials.login.stored";

    /// <summary>A login was replaced (retired by revision 3; old rows only).</summary>
    public const string Replaced = "credentials.login.replaced";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        Define(Created),
        Define(VaultCheckRequested),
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
        AuditAttributeSpec.Identifier("projectId", loggable: true),
        AuditAttributeSpec.Text("kind", 30, loggable: true));
}
