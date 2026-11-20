// File: IntakeDispatcherHostedService.cs
// The Platform API's dispatcher loop (threat model 5.6; controls EI-C36, EI-C48): under the SQL lease platformapi:intake-dispatcher (one instance at a time, like the
// trigger scheduler) it dispatches Stored messages every few seconds and, once per hour, nulls sender addresses older than EmailIntake:SenderRetentionDays
// (IntakeHousekeeping, EI-C48; rows stay deletable, the payload lives in the queue item or run under their retention). A lost lease stops the pass at once.
// RunPassAsync is one pass (QA-H1: the tests drive two instances over one REAL SQL lease and kill the holder's session): the lease handle is kept across passes
// while IsStillHeldAsync proves it, and released and re-acquired when it is lost.
// IntakeArtifactHousekeeping (EI-R09, run by the RUNNER's intake loop: only the Runner may update artifact rows) expires intake attachments that no stored message
// references 24 hours after they were written (the attachments of a crashed or abandoned attempt), so the artifact purge removes them.

using System.Data;
using AgentPlatform.Coordination.Application;
using AgentPlatform.EmailIntake.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>Nulls old sender addresses (EI-C48).</summary>
public sealed class IntakeHousekeeping
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the job.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    public IntakeHousekeeping(Func<string> connectionString) => _connectionString = connectionString;

    /// <summary>Nulls SenderAddress on rows older than the retention.</summary>
    /// <param name="retentionDays">The retention in days (at least 1).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of rows changed.</returns>
    public async Task<int> PurgeSenderAddressesAsync(int retentionDays, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE TOP (5000) intake.Messages SET SenderAddress = NULL WHERE SenderAddress IS NOT NULL AND CreatedAt < DATEADD(DAY, -@Days, SYSUTCDATETIME());";
        command.Add("@Days", SqlDbType.Int, Math.Max(1, retentionDays));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Expires unreferenced intake attachments (EI-R09).</summary>
public sealed class IntakeArtifactHousekeeping
{
    /// <summary>How long an unreferenced intake attachment is kept (threat model section 8).</summary>
    public static readonly TimeSpan UnreferencedLifetime = TimeSpan.FromHours(24);

    private readonly Func<string> _connectionString;

    /// <summary>Creates the job.</summary>
    /// <param name="connectionString">The platform connection string (the Runner's).</param>
    public IntakeArtifactHousekeeping(Func<string> connectionString) => _connectionString = connectionString;

    /// <summary>Sets ExpiresAt to now on intake artifacts older than 24 hours that no intake.MessageAttachments row references; the artifact purge then deletes them.</summary>
    /// <param name="now">Now (UTC; tests move it forward).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of artifacts expired.</returns>
    /// <remarks>Steps: one bounded UPDATE (at most 5000 rows) of Committed or Pending intake artifacts created before now minus 24 h with no attachment row and a later expiry.</remarks>
    public async Task<int> ExpireUnreferencedAsync(DateTime now, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE TOP (5000) a SET ExpiresAt = CASE WHEN a.CreatedAt > @Now THEN a.CreatedAt ELSE @Now END
FROM artifacts.Artifacts a
WHERE a.IntakeMessageId IS NOT NULL AND a.State <> N'Deleted' AND a.CreatedAt < @Cutoff AND a.ExpiresAt > @Now
  AND NOT EXISTS (SELECT 1 FROM intake.MessageAttachments ma WHERE ma.ArtifactId = a.ArtifactId);";
        command.Add("@Now", SqlDbType.DateTime2, now);
        command.Add("@Cutoff", SqlDbType.DateTime2, now - UnreferencedLifetime);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The outcome of one dispatcher pass.</summary>
public enum IntakeDispatcherPassOutcome
{
    /// <summary>Another holder has the lease; nothing was dispatched.</summary>
    NotLeader = 0,

    /// <summary>This instance held the lease and ran a batch.</summary>
    Dispatched = 1,

    /// <summary>The lease was held but is lost now (session ended); the handle was released and nothing more is dispatched until it is re-acquired.</summary>
    LeaseLost = 2,
}

/// <summary>Runs the dispatcher and the housekeeping under one SQL lease.</summary>
public sealed class IntakeDispatcherHostedService : BackgroundService
{
    /// <summary>The lease name.</summary>
    public const string LeaseName = "platformapi:intake-dispatcher";

    /// <summary>The batch size of one pass.</summary>
    public const int BatchSize = 50;

    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HousekeepingInterval = TimeSpan.FromHours(1);

    private readonly IDistributedLeaseFactory _leases;
    private readonly IServiceScopeFactory _scopes;
    private readonly IntakeHousekeeping _housekeeping;
    private readonly EmailIntakeOptions _options;
    private readonly ILogger<IntakeDispatcherHostedService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IDistributedLease? _lease;
    private DateTime _lastHousekeeping = DateTime.MinValue;

    /// <summary>Creates the service.</summary>
    public IntakeDispatcherHostedService(IDistributedLeaseFactory leases, IServiceScopeFactory scopes, IntakeHousekeeping housekeeping, IOptions<EmailIntakeOptions> options, ILogger<IntakeDispatcherHostedService> logger)
    {
        _leases = leases;
        _scopes = scopes;
        _housekeeping = housekeeping;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Runs ONE pass: holds (or tries to take) the lease, and while it is provably held dispatches a batch and, hourly, the housekeeping.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What happened.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No handle held: create one and try to acquire it (held elsewhere: dispose it, NotLeader).
    /// 2. Verify the lease is still held (the session may have been killed): lost -> dispose the handle, LeaseLost (the next pass tries to re-acquire).
    /// 3. Dispatch one batch with the lease re-checked before every message (the dispatcher stops the batch the moment it is lost).
    /// 4. Hourly: null sender addresses past retention (EI-C48). Dispatched.
    /// </remarks>
    public async Task<IntakeDispatcherPassOutcome> RunPassAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_lease is null)
            {
                var candidate = _leases.Create(LeaseName);
                if (!await candidate.TryAcquireAsync(cancellationToken).ConfigureAwait(false))
                {
                    await candidate.DisposeAsync().ConfigureAwait(false);
                    return IntakeDispatcherPassOutcome.NotLeader;
                }

                _lease = candidate;
            }

            var lease = _lease;
            if (!await lease.IsStillHeldAsync(cancellationToken).ConfigureAwait(false))
            {
                await ReleaseLeaseAsync().ConfigureAwait(false);
                _logger.LogWarning("Intake dispatcher lost its lease; dispatching stops until it is re-acquired.");
                return IntakeDispatcherPassOutcome.LeaseLost;
            }

            using (var scope = _scopes.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<IntakeDispatcherService>().DispatchOnceAsync(BatchSize, ct => lease.IsStillHeldAsync(ct), cancellationToken).ConfigureAwait(false);
            }

            if (DateTime.UtcNow - _lastHousekeeping > HousekeepingInterval && await lease.IsStillHeldAsync(cancellationToken).ConfigureAwait(false))
            {
                var purged = await _housekeeping.PurgeSenderAddressesAsync(_options.SenderRetentionDays, cancellationToken).ConfigureAwait(false);
                _lastHousekeeping = DateTime.UtcNow;
                if (purged > 0)
                {
                    _logger.LogInformation("Intake housekeeping nulled {Count} sender address(es) past retention.", purged);
                }
            }

            return IntakeDispatcherPassOutcome.Dispatched;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await ReleaseLeaseAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        ReleaseLeaseAsync().AsTask().GetAwaiter().GetResult();
        _gate.Dispose();
        base.Dispose();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: disabled (EmailIntake:Enabled false, the default): return. Loop every tick: RunPassAsync (the lease is kept across passes while held; a lost lease is
    /// released and re-tried next tick). Failures are logged by type; the loop continues.
    /// </remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Email intake dispatcher is disabled (EmailIntake:Enabled=false).");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunPassAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError("Intake dispatcher pass failed ({FailureType}); retrying.", ex.GetType().Name);
            }

            try
            {
                await Task.Delay(Tick, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Disposes the held lease handle (releases the lease); never throws.</summary>
    private async ValueTask ReleaseLeaseAsync()
    {
        var lease = Interlocked.Exchange(ref _lease, null);
        if (lease is null)
        {
            return;
        }

        try
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Releasing the intake dispatcher lease raised {FailureType}.", ex.GetType().Name);
        }
    }
}
