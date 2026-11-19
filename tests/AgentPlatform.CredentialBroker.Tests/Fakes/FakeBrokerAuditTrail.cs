// File: FakeBrokerAuditTrail.cs
// A spy IBrokerAuditTrail: records every entry and every authentication failure it receives, and can be told to fail REQUIRED writes (the grant) to prove
// that a grant whose platform audit write fails is not issued, and that a failing best-effort write never changes a decision.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using System.Collections.Concurrent;

using AgentPlatform.CredentialBroker.Application.Interfaces;

/// <summary>Records every platform audit entry the Broker's application layer produces.</summary>
public sealed class FakeBrokerAuditTrail : IBrokerAuditTrail
{
    private readonly ConcurrentQueue<(BrokerAuditEntry Entry, bool Required)> _entries = new();
    private readonly ConcurrentQueue<BrokerAuthFailureReason> _failures = new();

    /// <summary>When true, a REQUIRED write throws (the platform audit store is down).</summary>
    public bool FailRequired { get; set; }

    /// <summary>Every entry written, in order, with the mode it was written in.</summary>
    public IReadOnlyList<(BrokerAuditEntry Entry, bool Required)> Entries => _entries.ToArray();

    /// <summary>Every authentication failure recorded.</summary>
    public IReadOnlyList<BrokerAuthFailureReason> AuthFailures => _failures.ToArray();

    /// <inheritdoc/>
    public Task RecordAsync(BrokerAuditEntry entry, bool required, CancellationToken cancellationToken = default)
    {
        if (required && FailRequired)
        {
            throw new InvalidOperationException("simulated platform audit write failure");
        }

        _entries.Enqueue((entry, required));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task RecordAuthFailureAsync(BrokerAuthFailureReason reason, string method, string path, CancellationToken cancellationToken = default)
    {
        _failures.Enqueue(reason);
        return Task.CompletedTask;
    }
}
