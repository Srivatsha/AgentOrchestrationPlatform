// File: FakeAuditLogger.cs
// A spy IAuditLogger that records every call it received, in order - used to assert the
// audit-before-response ordering claim (see CredentialBrokerServiceTests) and to count
// deny-audit rows in the retry-storm test, without touching a real database.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using System.Collections.Concurrent;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Records every <see cref="RecordAsync"/> call it receives, in arrival order.</summary>
public sealed class FakeAuditLogger : IAuditLogger
{
    private readonly ConcurrentQueue<CredentialAuditEntry> _entries = new();

    /// <summary>Every entry recorded so far, in the order <see cref="RecordAsync"/> was called.</summary>
    public IReadOnlyCollection<CredentialAuditEntry> Entries => _entries.ToArray();

    /// <inheritdoc/>
    public Task RecordAsync(CredentialAuditEntry entry)
    {
        _entries.Enqueue(entry);
        return Task.CompletedTask;
    }
}
