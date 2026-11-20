// File: DispatchTestSupport.cs
// Test support for the dispatcher and cycle tests (review cycle 1):
//   * the assembly runs its test classes one at a time: the dispatcher's outbox and the Runner's list of Running intakes are database-wide, so a pass of one test must
//     never pick up (or move) another test's rows while that test asserts on them;
//   * DelegatingDispatchStore: the real SQL dispatch store with every member virtual, so a test overrides one member to inject a crash and can limit the outbox to its
//     own intakes;
//   * FrozenTimeProvider: a clock that only moves when the test moves it (QA-M4);
//   * StubMailbox / StubMailboxFactory: an IMailboxClient that serves scripted messages (UIDs or provider ids), so a cycle can run without a server (QA-M2, QA-M3).

using System.Collections.Concurrent;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Infrastructure;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>The real dispatch store; every member virtual; optionally limited to some intakes.</summary>
internal class DelegatingDispatchStore : IIntakeDispatchStore
{
    private readonly HashSet<Guid>? _intakes;

    /// <summary>Creates the store.</summary>
    /// <param name="intakes">When given, only these intakes' messages are listed.</param>
    public DelegatingDispatchStore(params Guid[] intakes)
    {
        _intakes = intakes.Length == 0 ? null : intakes.ToHashSet();
    }

    /// <summary>The real store.</summary>
    protected SqlIntakeDispatchStore Inner { get; } = new(() => IntakeHarness.ConnectionString);

    /// <inheritdoc/>
    public virtual async Task<IReadOnlyList<DispatchCandidate>> ListStoredAsync(int take, CancellationToken cancellationToken) =>
        _intakes is null
            ? await Inner.ListStoredAsync(take, cancellationToken).ConfigureAwait(false)
            : (await Inner.ListStoredAsync(int.MaxValue / 2, cancellationToken).ConfigureAwait(false)).Where(c => _intakes.Contains(c.IntakeId)).Take(take).ToList();

    /// <inheritdoc/>
    public virtual Task<DispatchTarget?> GetTargetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken) => Inner.GetTargetAsync(tenantId, intakeId, cancellationToken);

    /// <inheritdoc/>
    public virtual Task<Guid?> FindQueueItemAsync(Guid queueId, string reference, CancellationToken cancellationToken) => Inner.FindQueueItemAsync(queueId, reference, cancellationToken);

    /// <inheritdoc/>
    public virtual Task<Guid?> DeliverToQueueAsync(Guid messageId, Guid queueId, string reference, string payloadJson, Guid newItemId, CancellationToken cancellationToken) =>
        Inner.DeliverToQueueAsync(messageId, queueId, reference, payloadJson, newItemId, cancellationToken);

    /// <inheritdoc/>
    public virtual Task<Guid?> FindRunForMessageAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken) => Inner.FindRunForMessageAsync(tenantId, messageId, cancellationToken);

    /// <inheritdoc/>
    public virtual Task<bool> MarkDeliveredRunAsync(Guid messageId, Guid runId, CancellationToken cancellationToken) => Inner.MarkDeliveredRunAsync(messageId, runId, cancellationToken);

    /// <inheritdoc/>
    public virtual Task MarkFailedAndPauseAsync(Guid messageId, Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken) =>
        Inner.MarkFailedAndPauseAsync(messageId, tenantId, intakeId, reason, cancellationToken);

    /// <inheritdoc/>
    public virtual Task DeferAsync(Guid messageId, TimeSpan delay, bool countAttempt, CancellationToken cancellationToken) => Inner.DeferAsync(messageId, delay, countAttempt, cancellationToken);

    /// <inheritdoc/>
    public virtual Task<int> DeferTenantRunsAsync(Guid tenantId, TimeSpan delay, CancellationToken cancellationToken) => Inner.DeferTenantRunsAsync(tenantId, delay, cancellationToken);
}

/// <summary>A clock that moves only when told to.</summary>
public sealed class FrozenTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    /// <summary>Creates the clock at the given instant.</summary>
    /// <param name="now">The instant.</param>
    public FrozenTimeProvider(DateTimeOffset now) => _now = now;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>A scripted mailbox message.</summary>
/// <param name="Uid">The UID (0 for a provider-id message).</param>
/// <param name="ProviderMessageId">The provider id, or null.</param>
/// <param name="Raw">The raw RFC 5322 bytes.</param>
public sealed record StubMessage(long Uid, string? ProviderMessageId, byte[] Raw);

/// <summary>An IMailboxClient over scripted messages; records marks.</summary>
public sealed class StubMailbox : IMailboxClient
{
    /// <summary>The folder state the open returns.</summary>
    public MailboxFolderState Folder { get; set; } = new(1, true, true);

    /// <summary>The messages.</summary>
    public List<StubMessage> Messages { get; } = new();

    /// <summary>The marks made (uid or provider id, kind).</summary>
    public ConcurrentQueue<(long Uid, string? ProviderMessageId, MailboxMarkKind Kind)> Marks { get; } = new();

    /// <summary>Times the client was disposed.</summary>
    public int Disposed;

    /// <inheritdoc/>
    public Task<MailboxFolderState> OpenFolderAsync(string folder, CancellationToken cancellationToken) => Task.FromResult(Folder);

    /// <inheritdoc/>
    public Task<IReadOnlyList<MailboxMessageRef>> ListNewAsync(long afterUid, int max, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<MailboxMessageRef>>(Messages.Where(m => m.ProviderMessageId is not null || m.Uid > afterUid).Take(max)
            .Select(m => new MailboxMessageRef(m.Uid, m.ProviderMessageId, m.Raw.LongLength, DateTimeOffset.UtcNow)).ToList());

    /// <inheritdoc/>
    public Task<byte[]?> FetchRawAsync(MailboxMessageRef message, long maxBytes, CancellationToken cancellationToken) =>
        Task.FromResult<byte[]?>(Messages.Single(m => m.Uid == message.Uid && m.ProviderMessageId == message.ProviderMessageId).Raw);

    /// <inheritdoc/>
    public Task MarkAsync(MailboxMessageRef message, MailboxMarkKind kind, string? moveFolder, CancellationToken cancellationToken)
    {
        Marks.Enqueue((message.Uid, message.ProviderMessageId, kind));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<string>> ListFoldersAsync(int max, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(new[] { "INBOX" });

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Interlocked.Increment(ref Disposed);
        return ValueTask.CompletedTask;
    }
}

/// <summary>A factory that hands out one stub mailbox for IMAP targets.</summary>
public sealed class StubMailboxFactory : IMailboxClientFactory
{
    /// <summary>Creates the factory.</summary>
    /// <param name="mailbox">The mailbox every connect returns.</param>
    public StubMailboxFactory(StubMailbox mailbox) => Mailbox = mailbox;

    /// <summary>The mailbox.</summary>
    public StubMailbox Mailbox { get; }

    /// <summary>Connects made.</summary>
    public int Connects;

    /// <inheritdoc/>
    public bool Supports(string protocol) => true;

    /// <inheritdoc/>
    public Task<IMailboxClient> ConnectAsync(MailboxTarget target, MailboxCredential credential, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Connects);
        return Task.FromResult<IMailboxClient>(Mailbox);
    }
}
