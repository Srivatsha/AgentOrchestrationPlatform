// File: EmailIntakeWorker.cs
// The Runner's email intake worker (threat model 5.3; controls EI-C34, EI-C42): every tick it lists Running intakes, and for each one that is DUE (its last cycle
// started at least max(PollIntervalSeconds, 60 s) ago) it takes the SQL lease runner:email-intake:<intakeId> through IDistributedLeaseFactory, re-reads the intake
// under the lease, checks it is still due, and runs ONE cycle with the lease's IsStillHeldAsync as the proof of ownership (checked before every commit and mark).
// Two Runners never process the same intake at once; if the lease is lost mid-cycle the cycle stops and Claimed rows are taken over after five minutes.
// EmailIntakeHostedService drives the worker; EmailIntakeOptionsValidator stops a host whose configuration carries the Development pin or loopback switch in any
// environment other than Development (EI-C08).

using AgentPlatform.Coordination.Application;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>Runs due intake cycles under per-intake leases.</summary>
public sealed class EmailIntakeWorker
{
    private readonly IIntakeRunnerStore _intakes;
    private readonly IDistributedLeaseFactory _leases;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<EmailIntakeWorker> _logger;

    /// <summary>Creates the worker.</summary>
    /// <param name="intakes">The intake store.</param>
    /// <param name="leases">The SQL lease factory.</param>
    /// <param name="scopes">Scope factory (one scope per cycle).</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    public EmailIntakeWorker(IIntakeRunnerStore intakes, IDistributedLeaseFactory leases, IServiceScopeFactory scopes, TimeProvider time, ILogger<EmailIntakeWorker> logger)
    {
        _intakes = intakes;
        _leases = leases;
        _scopes = scopes;
        _time = time;
        _logger = logger;
    }

    /// <summary>The lease name of an intake.</summary>
    /// <param name="intakeId">The intake.</param>
    /// <returns>runner:email-intake:&lt;id&gt;.</returns>
    public static string LeaseName(Guid intakeId) => "runner:email-intake:" + intakeId.ToString("N");

    /// <summary>True when an intake is due: never polled, or its last cycle started at least the effective poll interval ago (floor 60 s, EI-C42).</summary>
    /// <param name="intake">The intake.</param>
    /// <param name="now">Now (UTC).</param>
    /// <returns>True when due.</returns>
    public static bool IsDue(RunnerIntake intake, DateTime now) =>
        intake.LastCycleAt is not { } last || now - last >= TimeSpan.FromSeconds(IntakeRules.EffectivePollInterval(intake.Settings.PollIntervalSeconds));

    /// <summary>Runs every due intake once.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of cycles run.</returns>
    /// <remarks>
    /// Steps:
    /// 1. List Running intakes; skip the ones not due.
    /// 2. Take the intake's lease (held elsewhere: skip); re-read the intake under the lease; still Running and due, else skip.
    /// 3. Run one cycle in a fresh scope, with IsStillHeldAsync as the lease check; dispose the lease (releases it).
    /// </remarks>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var ran = 0;
        foreach (var candidate in await _intakes.ListRunningAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!IsDue(candidate, _time.GetUtcNow().UtcDateTime))
            {
                continue;
            }

            await using var lease = _leases.Create(LeaseName(candidate.IntakeId));
            if (!await lease.TryAcquireAsync(cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var intake = await _intakes.FindAsync(candidate.TenantId, candidate.IntakeId, cancellationToken).ConfigureAwait(false);
            if (intake is null || intake.Status != IntakeStatuses.Running || !IsDue(intake, _time.GetUtcNow().UtcDateTime))
            {
                continue;
            }

            using var scope = _scopes.CreateScope();
            var cycles = scope.ServiceProvider.GetRequiredService<EmailIntakeCycleService>();
            var (code, counts) = await cycles.RunCycleAsync(intake, ct => lease.IsStillHeldAsync(ct), cancellationToken).ConfigureAwait(false);
            _logger.LogInformation(
                "Intake {IntakeId} cycle ended {Code}: {Listed} listed, {Stored} stored, {Refused} refused, {Skipped} skipped.",
                intake.IntakeId, code, counts.Listed, counts.Stored, counts.Refused, counts.Skipped);
            ran++;
        }

        return ran;
    }
}

/// <summary>Drives the intake worker in the Runner.</summary>
public sealed class EmailIntakeHostedService : BackgroundService
{
    private static readonly TimeSpan ArtifactHousekeepingInterval = TimeSpan.FromHours(1);

    private readonly EmailIntakeWorker _worker;
    private readonly EmailIntakeOptions _options;
    private readonly ILogger<EmailIntakeHostedService> _logger;
    private readonly IntakeArtifactHousekeeping? _artifacts;
    private readonly TimeProvider _time;
    private DateTime _lastArtifactHousekeeping = DateTime.MinValue;

    /// <summary>Creates the service.</summary>
    /// <param name="worker">The worker.</param>
    /// <param name="options">The options.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="artifacts">Expires unreferenced intake attachments hourly (EI-R09); null on a host that does not register it.</param>
    /// <param name="time">The clock (system when null).</param>
    public EmailIntakeHostedService(EmailIntakeWorker worker, IOptions<EmailIntakeOptions> options, ILogger<EmailIntakeHostedService> logger, IntakeArtifactHousekeeping? artifacts = null, TimeProvider? time = null)
    {
        _worker = worker;
        _options = options.Value;
        _logger = logger;
        _artifacts = artifacts;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: when enabled, loop: run once (a failure is logged by type and the loop continues); hourly, expire unreferenced intake attachments (EI-R09); then wait one tick (at least 5 s).</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Email intake worker is disabled (EmailIntake:Enabled=false).");
            return;
        }

        var tick = TimeSpan.FromSeconds(Math.Max(5, _options.WorkerTickSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _worker.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                var now = _time.GetUtcNow().UtcDateTime;
                if (_artifacts is not null && now - _lastArtifactHousekeeping > ArtifactHousekeepingInterval)
                {
                    _lastArtifactHousekeeping = now;
                    var expired = await _artifacts.ExpireUnreferencedAsync(now, stoppingToken).ConfigureAwait(false);
                    if (expired > 0)
                    {
                        _logger.LogInformation("Intake housekeeping expired {Count} unreferenced attachment artifact(s) older than 24 hours.", expired);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError("Email intake worker pass failed ({FailureType}); the next tick retries.", ex.GetType().Name);
            }

            try
            {
                await Task.Delay(tick, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}

/// <summary>Stops a host whose email intake settings are unsafe for its environment (EI-C08).</summary>
public sealed class EmailIntakeOptionsValidator : IValidateOptions<EmailIntakeOptions>
{
    private readonly string _environmentName;

    /// <summary>Creates the validator.</summary>
    /// <param name="environmentName">The host environment name.</param>
    public EmailIntakeOptionsValidator(string environmentName) => _environmentName = environmentName;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Outside exactly "Development": a configured PinnedSpkiSha256 or AllowLoopback fails validation (the host does not start).
    /// 2. A pin must be 64 hex characters; limits must be positive; the cycle budget at most 600 s.
    /// 3. Outside Development: Graph:BaseUrl and Graph:AuthorityUrl must be https://graph.microsoft.com and https://login.microsoftonline.com (EI-R05).
    /// </remarks>
    public ValidateOptionsResult Validate(string? name, EmailIntakeOptions options)
    {
        var failures = new List<string>();
        var development = string.Equals(_environmentName, "Development", StringComparison.Ordinal);
        var pin = options.Development.PinnedSpkiSha256;
        if (!development && (!string.IsNullOrWhiteSpace(pin) || options.Development.AllowLoopback))
        {
            failures.Add("EmailIntake:Development settings (PinnedSpkiSha256, AllowLoopback) are honoured only in the Development environment; remove them.");
        }

        if (!string.IsNullOrWhiteSpace(pin) && (pin.Trim().Length != 64 || !pin.Trim().All(Uri.IsHexDigit)))
        {
            failures.Add("EmailIntake:Development:PinnedSpkiSha256 must be 64 hexadecimal characters.");
        }

        if (options.TenantMessagesPerMinute < 1 || options.TenantBytesPerHour < 1 || options.MaxMessageBytes < 1024 || options.CycleBudgetSeconds is < 30 or > 600)
        {
            failures.Add("EmailIntake limits must be positive and CycleBudgetSeconds between 30 and 600.");
        }

        // EI-R05: the Graph client secret goes to the authority and the token to the Graph base; neither host is decided per tenant, so outside Development both are
        // pinned to Microsoft's public endpoints (https, port 443). Tests point them at a loopback stub in Development only.
        if (!development)
        {
            if (!IsPinned(options.Graph.BaseUrl, GraphHost))
            {
                failures.Add("EmailIntake:Graph:BaseUrl must be https://" + GraphHost + " outside Development.");
            }

            if (!IsPinned(options.Graph.AuthorityUrl, AuthorityHost))
            {
                failures.Add("EmailIntake:Graph:AuthorityUrl must be https://" + AuthorityHost + " outside Development.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    /// <summary>The only Graph host outside Development (EI-R05).</summary>
    public const string GraphHost = "graph.microsoft.com";

    /// <summary>The only token authority host outside Development (EI-R05).</summary>
    public const string AuthorityHost = "login.microsoftonline.com";

    /// <summary>True when the URL is https on port 443 to exactly the host, with no user info.</summary>
    /// <param name="url">The configured URL.</param>
    /// <param name="host">The required host.</param>
    /// <returns>True when pinned.</returns>
    private static bool IsPinned(string? url, string host) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Port == 443
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.Equals(uri.IdnHost, host, StringComparison.OrdinalIgnoreCase);
}
