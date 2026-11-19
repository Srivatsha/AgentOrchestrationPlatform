// File: FakeAuditLogger.cs
// A spy IAuditLogger that records every call it received, in order - used to assert the
// audit-before-response ordering claim (see CredentialBrokerServiceTests) and to count
// deny-audit rows in the retry-storm test, without touching a real database.
// build-connector-credentials: it can also be told to fail the write of rows matching a predicate, to prove that an audit failure after an issue
// revokes the lease.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using System.Collections.Concurrent;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Records every <see cref="RecordAsync"/> call it receives, in arrival order.</summary>
public sealed class FakeAuditLogger : IAuditLogger
{
    private readonly ConcurrentQueue<CredentialAuditEntry> _entries = new();

    /// <summary>When set, a row for which this returns true throws instead of being recorded.</summary>
    public Func<CredentialAuditEntry, bool>? FailWhen { get; set; }

    /// <summary>Every entry recorded so far, in the order <see cref="RecordAsync"/> was called.</summary>
    public IReadOnlyCollection<CredentialAuditEntry> Entries => _entries.ToArray();

    /// <inheritdoc/>
    public Task RecordAsync(CredentialAuditEntry entry)
    {
        if (FailWhen?.Invoke(entry) == true)
        {
            throw new InvalidOperationException("simulated audit write failure");
        }

        _entries.Enqueue(entry);
        return Task.CompletedTask;
    }
}
