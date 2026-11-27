// File: IPresenceCheck.cs
// The Broker's ports for the "is this login in the vault?" check (build-project-connections R3-B3 and R3-B4, security amendments SE-R01, SE-R03 and SE-R04). The Platform API queues a Pending row in
// security.CredentialPresenceChecks and never touches a credentials/* entry; the Credential Broker's hosted service claims rows through IPresenceCheckStore, re-validates every row, asks the secret
// backend (ISecretPresenceChecker) whether the entry EXISTS (never its value) and writes the answer back. Nothing here carries a username, password, vault path, entry name or vault error text.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

/// <summary>The answer of an existence check. A vault error, timeout or permission problem is <see cref="Unknown"/>, NEVER <see cref="Absent"/> (SE-R04).</summary>
public enum PresenceResult
{
    /// <summary>The entry exists and is usable.</summary>
    Present,

    /// <summary>The backend answered "not found" for the entry (or its current version is deleted, destroyed, disabled or expired).</summary>
    Absent,

    /// <summary>The check could not be made or the answer cannot be interpreted.</summary>
    Unknown,
}

/// <summary>One claimed Pending check.</summary>
/// <param name="CheckId">The row id.</param>
/// <param name="TenantId">The tenant that asked (from the row, which the Platform API filled from the validated principal).</param>
/// <param name="TargetType">The target type as stored.</param>
/// <param name="ScopeName">The scope name as stored.</param>
/// <param name="RequestedBy">The user who asked.</param>
/// <param name="RequestedAt">When.</param>
public sealed record PresenceCheckClaim(Guid CheckId, Guid TenantId, string TargetType, string ScopeName, Guid RequestedBy, DateTime RequestedAt);

/// <summary>Asks the secret backend whether a login's entry exists, following the SAME branch (static secret or dynamic role) the backend's issuance takes (SE-R01). Never reads a value.</summary>
public interface ISecretPresenceChecker
{
    /// <summary>Checks one login's entry.</summary>
    /// <param name="tenantId">The tenant (the entry name is bound to it).</param>
    /// <param name="targetType">The target type (validated as one name segment by the implementation).</param>
    /// <param name="scopeName">The scope name (validated as one name segment by the implementation).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Present, Absent or Unknown. Never throws for a vault failure.</returns>
    Task<PresenceResult> CheckAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);
}

/// <summary>The Broker's access to security.CredentialPresenceChecks and to the rows it re-validates a check against.</summary>
public interface IPresenceCheckStore
{
    /// <summary>Closes every Pending row older than the limit as Failed / Unknown, so a stale or abandoned claim cannot block the one-Pending index (SE-R03).</summary>
    /// <param name="olderThan">The age limit (5 minutes).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many rows were closed.</returns>
    Task<int> CloseStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken);

    /// <summary>Atomically claims up to <paramref name="batchSize"/> unclaimed Pending rows, oldest first (UPDATE ... OUTPUT with READPAST), so two Brokers never take the same row.</summary>
    /// <param name="batchSize">The most rows to claim.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The claimed rows.</returns>
    Task<IReadOnlyList<PresenceCheckClaim>> ClaimAsync(int batchSize, CancellationToken cancellationToken);

    /// <summary>The re-validation of SE-R03: both name segments pass the credential naming rule, the tenant registered the pair (a security.TenantCredentialScopes row) and the requester is a user of that tenant.</summary>
    /// <param name="claim">The claimed row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True only when both hold.</returns>
    Task<bool> IsValidAsync(PresenceCheckClaim claim, CancellationToken cancellationToken);

    /// <summary>Closes a claimed row Done with the answer.</summary>
    /// <param name="checkId">The row.</param>
    /// <param name="result">The answer.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the row was still Pending and is now closed.</returns>
    Task<bool> CompleteAsync(Guid checkId, PresenceResult result, CancellationToken cancellationToken);

    /// <summary>Closes a claimed row Failed / Unknown (an invalid row: no vault call was made).</summary>
    /// <param name="checkId">The row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the row was still Pending and is now closed.</returns>
    Task<bool> FailAsync(Guid checkId, CancellationToken cancellationToken);
}
