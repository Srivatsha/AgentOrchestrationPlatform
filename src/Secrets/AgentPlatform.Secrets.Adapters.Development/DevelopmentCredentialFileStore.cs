// File: DevelopmentCredentialFileStore.cs
// Development tooling and test seeding ONLY (build-project-connections R3-B2, owner 2026-11-26: the platform never takes or writes a login). It writes one row of the Development
// credentials file (Secrets:Development:CredentialsFile, the scripts/.logs/dev-logins.json format) that the Credential Broker's DevelopmentSecretStore reads by name. NO host composes it:
// the Platform API no longer registers a login writer (the ICredentialSecretWriter port is gone), and a person adds a Development login with scripts/dev-add-vault-login.ps1. It has no
// read method and refuses to be constructed outside Development. Its CredentialsFileKey constant is the one name of the setting that names the file. Nothing here logs, returns or throws
// a username, a password or the file path.

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Adapters.Development;

/// <summary>Writes logins to the Development credentials file; Development tooling and tests only, composed by no host.</summary>
public sealed class DevelopmentCredentialFileStore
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

    /// <summary>Stores the login row (creating or replacing it).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (validated and lower-cased).</param>
    /// <param name="scopeName">The scope name (validated and lower-cased).</param>
    /// <param name="fields">Exactly username and password.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A completed task.</returns>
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
