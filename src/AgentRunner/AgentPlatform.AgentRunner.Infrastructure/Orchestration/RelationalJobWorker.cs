// File: RelationalJobWorker.cs
// The Runner's worker for the relational Test, Discover and QueryTest jobs of the connection wizard (build-connection-wizard part B; connection-wizard.md 5.6.2; control W40; relational model R40, R42-R44).
// The Platform API NEVER connects to a customer database: it inserts a row into connectors.RelationalIntrospectionJobs (ids only, JobKind Test or Introspection) and this worker, in the
// execution zone, claims it (a short transaction with UPDLOCK, READPAST: two Runners never take the same job) and runs it through the engine's registered IConnectionEngineDescriptor,
// which resolves the connection by id and tenant, takes the run-less probe lease through BrokerDatabaseLoginSource, connects, and returns a code (a Test also warnings and the elapsed
// time; an introspection a metadata-only proposal). The worker stores the result on the same row with a conditional update (Running to Completed or Failed) and expires jobs no Runner
// finished (so the one-open-job index frees the connection). A QueryTest job (project connections part b) is claimed the same way; the engine takes its payload (clearing the sample values in the
// same statement), runs the query under the SE-B04 bounds and the worker stores ResultJson on the payload row with ResultPurgeAfter = now + 15 minutes. No external call is made inside a database transaction; the job row carries ids, codes, counts and a metadata proposal
// only, never a value, address, login or driver message.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.Coordination.Infrastructure;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Wizard;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Claims and runs relational Test and Discover jobs.</summary>
public sealed class RelationalJobWorker
{
    /// <summary>How long a job may stay open before it is expired.</summary>
    public static readonly TimeSpan JobLifetime = TimeSpan.FromMinutes(5);

    private readonly IRelationalJobResultStore? _store;
    private readonly IConnectionEngineDescriptorRegistry _descriptors;
    private readonly ILogger<RelationalJobWorker> _logger;
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";

    /// <summary>Creates the worker.</summary>
    /// <param name="store">Claims jobs and stores their results; null on a host with no platform database connection (the worker then idles).</param>
    /// <param name="descriptors">The engine descriptors (the SqlServer descriptor runs Test and Discover).</param>
    /// <param name="logger">Logs ids and codes only.</param>
    public RelationalJobWorker(IConnectionEngineDescriptorRegistry descriptors, ILogger<RelationalJobWorker> logger, IRelationalJobResultStore? store = null)
    {
        _store = store;
        _descriptors = descriptors;
        _logger = logger;
    }

    /// <summary>Claims and runs at most one job.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>1 when a job was run, otherwise 0.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Expire jobs older than five minutes (a claim that never finished, or a request no Runner took).
    /// 2. Claim the oldest Pending job (ids and kind only).
    /// 3. Run it through the SqlServer descriptor: a LinkLoginCheck stores its code, write-right warnings, elapsed time and evidence hash with one update; a QueryTest stores its code and result document (a crash is a generic failure with no result); Test stores the code, warnings and elapsed time; Introspection stores the outcome and proposal. A crash inside the engine is a generic failure code.
    /// </remarks>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        if (_store is null)
        {
            return 0;
        }

        await _store.ExpireStaleAsync(JobLifetime, cancellationToken).ConfigureAwait(false);
        var job = await _store.ClaimNextAsync(_instance, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return 0;
        }

        var descriptor = _descriptors.Find(RelationalConstants.EngineType, RelationalConstants.SqlServerProvider);
        _logger.LogInformation("Relational job {JobId} ({Kind}) claimed for connection {ConnectionId}.", job.JobId, job.Kind, job.ConnectionId);
        if (string.Equals(job.Kind, RelationalJobKinds.QueryTest, StringComparison.Ordinal))
        {
            QueryTestOutcome outcome;
            try
            {
                outcome = descriptor is null
                    ? new QueryTestOutcome(RelationalErrorCodes.EngineNotAvailable, null, 0)
                    : await descriptor.QueryTestAsync(job, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Relational query test job {JobId} raised {FailureType}.", job.JobId, ex.GetType().Name);
                outcome = new QueryTestOutcome(RelationalErrorCodes.DbQueryFailed, null, 0);
            }

            await _store.CompleteQueryTestAsync(job, outcome, DateTime.UtcNow + QueryTestLimits.ResultLifetime, cancellationToken).ConfigureAwait(false);
        }
        else if (string.Equals(job.Kind, RelationalJobKinds.LinkLoginCheck, StringComparison.Ordinal))
        {
            // build-project-connections-b L2: a write-rights check of a link revision's own login; no data is read. The result carries the evidence hash only when the Runner pinned the target.
            ConnectionTestResult result;
            try
            {
                result = descriptor is null
                    ? new ConnectionTestResult(RelationalErrorCodes.EngineNotAvailable, Array.Empty<string>(), 0)
                    : await descriptor.LinkLoginCheckAsync(job, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Relational link login check job {JobId} raised {FailureType}.", job.JobId, ex.GetType().Name);
                result = new ConnectionTestResult(RelationalErrorCodes.DbQueryFailed, Array.Empty<string>(), 0);
            }

            await _store.CompleteLinkLoginCheckAsync(job, result, cancellationToken).ConfigureAwait(false);
        }
        else if (string.Equals(job.Kind, RelationalJobKinds.Test, StringComparison.Ordinal))
        {
            ConnectionTestResult result;
            try
            {
                result = descriptor is null
                    ? new ConnectionTestResult(RelationalErrorCodes.EngineNotAvailable, Array.Empty<string>(), 0)
                    : await descriptor.TestAsync(job, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Relational test job {JobId} raised {FailureType}.", job.JobId, ex.GetType().Name);
                result = new ConnectionTestResult(RelationalErrorCodes.DbQueryFailed, Array.Empty<string>(), 0);
            }

            await _store.CompleteTestAsync(job, result, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            DiscoveryOutcome outcome;
            try
            {
                outcome = descriptor is null
                    ? new DiscoveryOutcome(RelationalErrorCodes.EngineNotAvailable, null, 0, 0)
                    : await descriptor.DiscoverAsync(job, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Relational discovery job {JobId} raised {FailureType}.", job.JobId, ex.GetType().Name);
                outcome = new DiscoveryOutcome(RelationalErrorCodes.DbQueryFailed, null, 0, 0);
            }

            await _store.CompleteAsync(job, outcome, cancellationToken).ConfigureAwait(false);
        }

        return 1;
    }
}

/// <summary>Runs <see cref="RelationalJobWorker"/> on a short poll in the Runner host.</summary>
public sealed class RelationalJobHostedService : BackgroundService
{
    private readonly RelationalJobWorker _worker;
    private readonly IConfiguration _configuration;
    private readonly ILogger<RelationalJobHostedService> _logger;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="worker">The worker.</param>
    /// <param name="configuration">Host configuration (BackgroundServices:Enabled, RelationalJobs:WorkerEnabled, RelationalJobs:PollSeconds).</param>
    /// <param name="logger">Logger.</param>
    public RelationalJobHostedService(RelationalJobWorker worker, IConfiguration configuration, ILogger<RelationalJobHostedService> logger)
    {
        _worker = worker;
        _configuration = configuration;
        _logger = logger;
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.AreBackgroundServicesEnabled() || !_configuration.GetValue("RelationalJobs:WorkerEnabled", true))
        {
            return;
        }

        var poll = TimeSpan.FromSeconds(Math.Max(1, _configuration.GetValue("RelationalJobs:PollSeconds", 2)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await _worker.RunOnceAsync(stoppingToken).ConfigureAwait(false) > 0)
                {
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("The relational job worker pass failed ({FailureType}); it will retry.", ex.GetType().Name);
            }

            try
            {
                await Task.Delay(poll, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
