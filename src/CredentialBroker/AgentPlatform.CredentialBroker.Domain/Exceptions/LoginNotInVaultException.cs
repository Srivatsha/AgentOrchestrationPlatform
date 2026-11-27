// File: LoginNotInVaultException.cs
// Thrown by ISecretBackend.IssueAsync when the backend answered "not found" for the login's entry (build-project-connections R3-B5, SE-R05): a static secret that does not exist, or a dynamic
// role nobody created. It is distinct from every other backend failure: only THIS result (never a timeout, a permission refusal or an unreadable answer) may become the Broker's
// LoginNotInVault denial. The backend raises it from its not-found result only, and the Broker converts it to a denial AFTER every policy check has passed, so a caller that fails policy never learns
// whether an entry exists. The message is fixed and never carries a name, a path or a vault text.

namespace AgentPlatform.CredentialBroker.Domain.Exceptions;

/// <summary>The secret backend says the login's entry does not exist.</summary>
public sealed class LoginNotInVaultException : Exception
{
    /// <summary>The fixed message.</summary>
    public const string SafeMessage = "The login is not in the vault.";

    /// <summary>Creates the exception with the fixed message.</summary>
    /// <param name="inner">The backend's own not-found exception (kept for the Broker's log only).</param>
    public LoginNotInVaultException(Exception? inner = null)
        : base(SafeMessage, inner)
    {
    }
}
