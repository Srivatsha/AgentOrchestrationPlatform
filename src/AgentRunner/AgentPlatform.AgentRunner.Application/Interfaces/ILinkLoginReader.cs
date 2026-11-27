// File: ILinkLoginReader.cs
// Two small ports for the plain "login not in the vault" message (build-project-connections R3-B5, security amendments SE-R05 and SE-R06). When the Credential Broker denies a lease with
// LOGIN_NOT_IN_VAULT (every policy check passed and the vault says the entry does not exist), the Runner tells the project in plain words which login and which vault entry:
//   "The login <login name> is not in the vault yet. Ask your vault team to store it at <vault entry name>."
//   * ILinkLoginReader   reads, FRESH and read-only, the login name (the Credential asset's name) and the frozen pair of the run's project link to the connection. The project comes from the run.
//   * IVaultEntryNamer   builds the LOGICAL entry name from the run's own tenant id, the frozen target type and scope name (CredentialSecretNaming, in the form the Broker's backend reads:
//                        CredentialLogins:VaultEntryForm). It never returns an adapter's mount, path prefix or physical name.
// Owner decision (2026-11-26): the entry name may appear in the step error shown to the project. It is NEVER logged and NEVER put in a span or an audit record: the message goes only into the node's error.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>The login of a project link: its display name and the frozen pair.</summary>
/// <param name="LoginName">The Credential asset's name (what people call the login).</param>
/// <param name="TargetType">The frozen target type.</param>
/// <param name="ScopeName">The frozen scope name.</param>
public sealed record LinkLoginFacts(string LoginName, string TargetType, string ScopeName);

/// <summary>Reads the login of the run's project link to a connection.</summary>
public interface ILinkLoginReader
{
    /// <summary>Reads the login of the approved link of (the run's project, the connection), fresh on every call.</summary>
    /// <param name="tenantId">The run's tenant (from the validated run context).</param>
    /// <param name="runId">The run; its project is read from the platform's rows.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The facts, or null when there is no approved link, no login, or any read failure (never an exception).</returns>
    Task<LinkLoginFacts?> FindAsync(Guid tenantId, Guid runId, Guid connectionId, CancellationToken cancellationToken);
}

/// <summary>Builds the logical vault entry name shown in the plain message.</summary>
public interface IVaultEntryNamer
{
    /// <summary>Builds the entry name.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="targetType">The frozen target type.</param>
    /// <param name="scopeName">The frozen scope name.</param>
    /// <returns>The logical entry name, or null when the pair is not a valid name (no message detail is then shown).</returns>
    string? EntryName(Guid tenantId, string targetType, string scopeName);
}
