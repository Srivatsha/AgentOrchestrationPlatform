// File: DevelopmentCredentialFileStore.cs
// The Development implementation of the WRITE-ONLY login writer (ICredentialSecretWriter, build-browser-connection-wizard A5). It stores a login a user typed in the Console as one
// row of the Development credentials file (Secrets:Development:CredentialsFile, the scripts/.logs/dev-logins.json format), which the Credential Broker's DevelopmentSecretStore reads
// by name, so the next connection test or run uses the login WITHOUT restarting the Broker. It has no read method. It refuses to be constructed outside Development (a plain text
// file is never a production store); production writers (HashiCorp, Azure Key Vault, Conjur) are a named follow-up. The name rule is the one shared function in the Secrets domain.
// Nothing here logs, returns or throws a username, a password or the file path.

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Adapters.Development;

/// <summary>Writes logins to the Development credentials file; write only, Development only.</summary>
public sealed class DevelopmentCredentialFileStore : ICredentialSecretWriter
{
    /// <summary>The configuration key (under Secrets:Development) that names the credentials file.</summary>
    public const string CredentialsFileKey = "Secrets:Development:CredentialsFile";

    private readonly string _path;

    /// <summary>Creates the writer.</summary>
    /// <param name="credentialsFile">The credentials file path.</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <exception cref="SecretConfigurationException">The environment is not Development, or the path is empty (the message never holds the path).</exception>
    public DevelopmentCredentialFileStore(string? credentialsFile, bool isDevelopment)
    {
        if (!isDevelopment)
        {
            throw new SecretConfigurationException("The Development credential file store can only be used when the host environment is Development.");
        }

        if (string.IsNullOrWhiteSpace(credentialsFile))
        {
            throw new SecretConfigurationException("A credentials file path is required for the Development login store (CredentialLogins:Development:File).");
        }

        _path = Path.GetFullPath(credentialsFile);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Validate the target type and scope name with the shared rule (a bad one throws ArgumentException before any file is touched).
    /// 2. Require exactly the fields username and password, both non-empty (anything else is refused with a fixed message).
    /// 3. Upsert the row under the cross-process lock with an atomic swap (see DevLoginsFile).
    /// </remarks>
    public Task StoreAsync(Guid tenantId, string targetType, string scopeName, SecretFields fields, CancellationToken ct)
    {
        var kind = CredentialSecretNaming.Segment(targetType);
        var scope = CredentialSecretNaming.Segment(scopeName);
        var values = fields.Reveal();
        if (values.Count != 2
            || !values.TryGetValue("username", out var username) || string.IsNullOrEmpty(username)
            || !values.TryGetValue("password", out var password) || string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("A login must be exactly a username and a password.");
        }

        ct.ThrowIfCancellationRequested();
        DevLoginsFile.Upsert(_path, tenantId, kind, scope, username, password);
        return Task.CompletedTask;
    }
}
