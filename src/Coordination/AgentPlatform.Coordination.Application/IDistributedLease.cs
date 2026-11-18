// File: IDistributedLease.cs
// The ports of the Coordination component (build-platform-api-consolidation): a named, exclusive, cross-process lease.
// Used so that exactly ONE instance of a multi-instance host runs a singleton background job at a time (the trigger
// scheduler and the SLA escalation sweep, in the Platform API).
//
// Contract: a lease object represents one holder's attempt to own one named lease. TryAcquireAsync never blocks (it
// answers "held by someone else" immediately). While held, IsStillHeldAsync is the holder's proof of ownership: it must
// answer false the moment ownership is lost (connection dropped, session killed, lock gone), and a holder that gets
// false must stop its guarded work before anyone else can rely on exclusivity. Disposing the lease releases it; a crash
// releases it too, because the SQL implementation ties ownership to a database session that dies with the process.
// The lease uses NO tables.

namespace AgentPlatform.Coordination.Application;

/// <summary>One holder's handle on one named, exclusive lease.</summary>
public interface IDistributedLease : IAsyncDisposable
{
    /// <summary>Gets the lease name, for example <c>platformapi:trigger-scheduler</c>.</summary>
    string Name { get; }

    /// <summary>Tries once, without waiting, to take the lease.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when this handle now holds the lease; false when another holder has it.</returns>
    Task<bool> TryAcquireAsync(CancellationToken cancellationToken);

    /// <summary>Verifies, against the store, that this handle still holds the lease.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True only when the lease is provably still held; any failure to prove it (broken connection, lock absent) is false.</returns>
    Task<bool> IsStillHeldAsync(CancellationToken cancellationToken);
}

/// <summary>Creates lease handles over one coordination store.</summary>
public interface IDistributedLeaseFactory
{
    /// <summary>Creates a new, not-yet-acquired handle for the named lease.</summary>
    /// <param name="name">The lease name; handles with the same name contend for the same lease.</param>
    /// <returns>A new handle.</returns>
    IDistributedLease Create(string name);
}
