// File: CredentialSecretWriter.cs
// The WRITE-ONLY port that stores a customer login (username and password) in the platform's secret vault (build-browser-connection-wizard A5, "logins by name").
// There is deliberately NO read method here and none may be added: the Platform API stores a login and never reads it back; only the Credential Broker reads it, under the same
// name (CredentialSecretNaming.StaticName), and hands it to the run that is entitled to it. Production writers (HashiCorp KV, Azure Key Vault, CyberArk Conjur) are a named
// follow-up and must hold a write-only policy (create and update on credentials/*, no read, no list, no delete); see docs/secrets.md. Only an adapter project under
// src/Secrets/*Adapters* may talk to a vault.

using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Application;

/// <summary>Stores or replaces the login of one (tenant, target type, scope name). Write only.</summary>
public interface ICredentialSecretWriter
{
    /// <summary>Stores the fields under credentials/&lt;tenant&gt;/&lt;target&gt;/&lt;scope&gt; (creating the secret or replacing its current value).</summary>
    /// <param name="tenantId">The tenant (from the validated principal).</param>
    /// <param name="targetType">The target type (Browser, Relational, Mailbox); validated and lower-cased by <see cref="CredentialSecretNaming"/>.</param>
    /// <param name="scopeName">The scope name; validated and lower-cased by <see cref="CredentialSecretNaming"/>.</param>
    /// <param name="fields">The fields, exactly username and password (redacted when printed; never logged).</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="ArgumentException">The target type or scope name is not one valid name segment (the message never echoes it).</exception>
    /// <exception cref="SecretProviderUnavailableException">The vault could not take the write (the message never holds a value).</exception>
    Task StoreAsync(Guid tenantId, string targetType, string scopeName, SecretFields fields, CancellationToken ct);
}
