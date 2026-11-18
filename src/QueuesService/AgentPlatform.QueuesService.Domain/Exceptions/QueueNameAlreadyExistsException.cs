// File: QueueNameAlreadyExistsException.cs
// Thrown by CreateQueueAsync when the database's UNIQUE (TenantId, Name) index
// (UQ_WorkQueues_Tenant_Name) rejects the insert. Raised from an insert-first catch of the SQL
// unique-violation, never from a check-then-insert, so two concurrent creates cannot both pass.

namespace AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>Thrown when a queue with the same name already exists in the caller's tenant.</summary>
public sealed class QueueNameAlreadyExistsException : Exception
{
    /// <summary>The name that collided.</summary>
    public string Name { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="name">The queue name that already exists in the tenant.</param>
    /// <param name="inner">The database exception that reported the violation.</param>
    public QueueNameAlreadyExistsException(string name, Exception? inner = null)
        : base($"A queue named '{name}' already exists.", inner)
    {
        Name = name;
    }
}
