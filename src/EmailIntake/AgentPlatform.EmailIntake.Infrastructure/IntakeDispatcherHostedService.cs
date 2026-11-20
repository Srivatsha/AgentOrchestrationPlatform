// File: IntakeDispatcherHostedService.cs
// The Platform API's dispatcher loop (threat model 5.6; controls EI-C36, EI-C48): under the SQL lease platformapi:intake-dispatcher (one instance at a time, like the
// trigger scheduler) it dispatches Stored messages every few seconds and, once per hour, nulls sender addresses older than EmailIntake:SenderRetentionDays
// (IntakeHousekeeping, EI-C48; rows stay deletable, the payload lives in the queue item or run under their retention). A lost lease stops the pass at once.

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

/// <summary>Runs the dispatcher and the housekeeping under one SQL lease.</summary>
public sealed class IntakeDispatcherHostedService : BackgroundService
{
    /// <summary>The lease name.</summary>
    public const string LeaseName = "platformapi:intake-dispatcher";

    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HousekeepingInterval = TimeSpan.FromHours(1);

    private readonly IDistributedLeaseFactory _leases;
    private readonly IServiceScopeFactory _scopes;
    private readonly IntakeHousekeeping _housekeeping;
    private readonly EmailIntakeOptions _options;
    private readonly ILogger<IntakeDispatcherHostedService> _logger;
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

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: disabled (EmailIntake:Enabled false, the default): return. Loop: take the lease (held elsewhere: wait); while held, dispatch a batch and run housekeeping hourly; on lease loss release and retry later.
    /// Failures are logged by type; the loop continues.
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
                await using var lease = _leases.Create(LeaseName);
                if (await lease.TryAcquireAsync(stoppingToken).ConfigureAwait(false))
                {
                    while (!stoppingToken.IsCancellationRequested && await lease.IsStillHeldAsync(stoppingToken).ConfigureAwait(false))
                    {
                        using (var scope = _scopes.CreateScope())
                        {
                            await scope.ServiceProvider.GetRequiredService<IntakeDispatcherService>().DispatchOnceAsync(50, ct => lease.IsStillHeldAsync(ct), stoppingToken).ConfigureAwait(false);
                        }

                        if (DateTime.UtcNow - _lastHousekeeping > HousekeepingInterval)
                        {
                            var purged = await _housekeeping.PurgeSenderAddressesAsync(_options.SenderRetentionDays, stoppingToken).ConfigureAwait(false);
                            _lastHousekeeping = DateTime.UtcNow;
                            if (purged > 0)
                            {
                                _logger.LogInformation("Intake housekeeping nulled {Count} sender address(es) past retention.", purged);
                            }
                        }

                        await Task.Delay(Tick, stoppingToken).ConfigureAwait(false);
                    }
                }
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
}
