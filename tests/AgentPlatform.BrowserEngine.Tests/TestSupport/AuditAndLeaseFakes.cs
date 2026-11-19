// File: AuditAndLeaseFakes.cs
// Recording fakes for the seams of the secure paths, shared by the runtime tests (no browser) and the live tests (real Chromium): the engine audit seam (records every event with its
// order and time, and can be told to throw on the REQUIRED ones), the credential delivery audit, a Broker-like leaser (records every lease and revoke and hands out a marker secret),
// the upload resolver, and a free-memory probe. They hold the marker secret only inside the leaser; every sink search in the tests looks for that marker.

using System.Collections.Concurrent;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;

namespace AgentPlatform.BrowserEngine.Tests.TestSupport;

/// <summary>A free-memory probe with a fixed answer.</summary>
public sealed class FixedMemoryProbe : IFreeMemoryProbe
{
    private readonly long _megabytes;

    /// <summary>Creates the probe.</summary>
    /// <param name="megabytes">The free memory it reports.</param>
    public FixedMemoryProbe(long megabytes) => _megabytes = megabytes;

    /// <inheritdoc/>
    public long FreeMegabytes() => _megabytes;
}

/// <summary>Records every engine audit event with its order and time.</summary>
public sealed class RecordingAudit : IBrowserSessionAudit
{
    /// <summary>The recorded events, in the order they were written.</summary>
    private readonly ConcurrentQueue<(string Event, string Detail, DateTime Utc)> _events = new();

    /// <summary>Gets or sets whether the REQUIRED audits (open, secure text used, upload) throw.</summary>
    public bool FailRequired { get; set; }

    /// <summary>Every event in order: name, a detail without values, and the time it was written.</summary>
    public IReadOnlyList<(string Event, string Detail, DateTime Utc)> Events => _events.ToArray();

    /// <summary>The names of the events in order.</summary>
    public IReadOnlyList<string> Names => _events.Select(e => e.Event).ToArray();

    /// <summary>All details joined (for a marker search).</summary>
    public string Text => string.Join('\n', _events.Select(e => e.Event + "|" + e.Detail));

    /// <summary>Records one event with the time it was written.</summary>
    private void Add(string name, string detail) => _events.Enqueue((name, detail, DateTime.UtcNow));

    /// <inheritdoc/>
    public Task OpenedAsync(BrowserSessionOpened record, CancellationToken cancellationToken)
    {
        if (FailRequired)
        {
            throw new InvalidOperationException("injected audit failure");
        }

        Add("opened", record.HandlePrefix + "|" + record.Mode);
        return Task.CompletedTask;
    }

    /// <summary>The close records in order (the project, reason and ids of each).</summary>
    public ConcurrentQueue<BrowserSessionClosed> ClosedRecords { get; } = new();

    /// <inheritdoc/>
    public Task ClosedAsync(BrowserSessionClosed record)
    {
        ClosedRecords.Enqueue(record);
        Add("closed", record.Reason + "|" + record.HandlePrefix);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SecureTextUsedAsync(BrowserAuditContext context, string scopeName, SecureTextFacts facts, CancellationToken cancellationToken)
    {
        if (FailRequired)
        {
            throw new InvalidOperationException("injected audit failure");
        }

        Add("secure_text.used", scopeName + "|" + facts.TargetHost + "|" + facts.FieldKind + "|" + facts.FrameDepth);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task SecureTextRefusedAsync(BrowserAuditContext context, string scopeName, string targetHost, string reasonCode)
    {
        Add("secure_text.refused", scopeName + "|" + targetHost + "|" + reasonCode);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task FileUploadedAsync(BrowserAuditContext context, int fileCount, long totalBytes, string targetHost, CancellationToken cancellationToken)
    {
        if (FailRequired)
        {
            throw new InvalidOperationException("injected audit failure");
        }

        Add("file.uploaded", fileCount + "|" + totalBytes + "|" + targetHost);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DownloadStoredAsync(BrowserAuditContext context, Guid? artifactId, long sizeBytes, string sourceHost, string? reasonCode)
    {
        Add("download.stored", (artifactId is null ? "none" : "artifact") + "|" + sizeBytes + "|" + sourceHost + "|" + reasonCode);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task OutboundRefusedAsync(BrowserOutboundRefusal refusal)
    {
        Add("outbound.refused", refusal.HandlePrefix + "|" + refusal.Host + "|" + refusal.ReasonCode);
        return Task.CompletedTask;
    }
}

/// <summary>Records credential deliveries.</summary>
public sealed class RecordingDeliveryAudit : IConnectorSecretDeliveryAudit
{
    /// <summary>The recorded deliveries, in the order they were written.</summary>
    private readonly ConcurrentQueue<(ConnectorSecretDelivery Delivery, bool Required, DateTime Utc)> _records = new();

    /// <summary>Gets or sets whether a REQUIRED write throws.</summary>
    public bool FailRequired { get; set; }

    /// <summary>The records in order.</summary>
    public IReadOnlyList<(ConnectorSecretDelivery Delivery, bool Required, DateTime Utc)> Records => _records.ToArray();

    /// <inheritdoc/>
    public Task RecordAsync(ConnectorSecretDelivery delivery, bool required, CancellationToken cancellationToken = default)
    {
        if (required && FailRequired)
        {
            throw new InvalidOperationException("injected audit failure");
        }

        _records.Enqueue((delivery, required, DateTime.UtcNow));
        return Task.CompletedTask;
    }
}

/// <summary>A Broker double: hands out a marker secret and records every lease and revoke.</summary>
public sealed class FakeLeaser : ISecureValueLeaser
{
    private int _leased;
    private int _revoked;

    /// <summary>The secret every lease holds (a random marker the sink searches look for).</summary>
    public string Marker { get; } = "BEMARK-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9));

    /// <summary>The username every lease holds.</summary>
    public string UserMarker { get; } = "BEUSER-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(9));

    /// <summary>Gets or sets whether a lease request fails.</summary>
    public bool Fail { get; set; }

    /// <summary>How many leases were taken.</summary>
    public int Leased => Volatile.Read(ref _leased);

    /// <summary>How many were revoked.</summary>
    public int Revoked => Volatile.Read(ref _revoked);

    /// <summary>The tenants leases were minted for.</summary>
    public ConcurrentBag<Guid> Tenants { get; } = new();

    /// <summary>The scope names asked for.</summary>
    public ConcurrentBag<string> Scopes { get; } = new();

    /// <inheritdoc/>
    public Task<ISecureValueLease> LeaseAsync(Guid tenantId, Guid runId, string nodeId, string scopeName, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            throw new InvalidOperationException("injected lease failure");
        }

        Interlocked.Increment(ref _leased);
        Tenants.Add(tenantId);
        Scopes.Add(scopeName);
        return Task.FromResult<ISecureValueLease>(new Lease(this));
    }

    private sealed class Lease : ISecureValueLease
    {
        private readonly FakeLeaser _owner;

        /// <summary>Creates the lease over its leaser.</summary>
        public Lease(FakeLeaser owner) => _owner = owner;

        /// <summary>Reveals the username marker for the username field and the password marker for any other field.</summary>
        public SecretText? Reveal(string field) => new(field == "username" ? _owner.UserMarker : _owner.Marker);

        /// <summary>Counts the revoke on the leaser.</summary>
        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _owner._revoked);
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>An upload resolver over a fixed dictionary of ids to files; any other reference gives null.</summary>
public sealed class FakeUploads : IBrowserUploadResolver
{
    /// <summary>The files by artifact id text.</summary>
    public Dictionary<string, UploadFile> Files { get; } = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public Task<IReadOnlyList<UploadFile>?> ResolveAsync(Guid tenantId, Guid runId, IReadOnlyList<string> references, CancellationToken cancellationToken)
    {
        var found = new List<UploadFile>();
        foreach (var reference in references)
        {
            if (!Files.TryGetValue(reference, out var file))
            {
                return Task.FromResult<IReadOnlyList<UploadFile>?>(null);
            }

            found.Add(file);
        }

        return Task.FromResult<IReadOnlyList<UploadFile>?>(found);
    }
}
