// File: ConnectorCatalogRegistrationHostedService.cs
// Registers every connector this Runner can construct in the connector catalog when the Runner starts (owner decision,
// 2026-11-14: runtime connectors register themselves; no API and no migration writes their rows). It drives the existing
// IConnectorRegistrationService.RegisterAsync with the definitions (manifests) the Toolkit ships, so the catalog's operations,
// schemas and Status come from data, and a connector the Runner cannot construct is refused by the registration service.
//
// Startup failure policy (decided and documented here):
//   * A TRANSIENT failure (the catalog database is unreachable, times out, or a write fails) is retried per connector with
//     exponential backoff, at most MaxAttempts times (default 4: waits of 2, 4 and 8 seconds), then logged at Error and the
//     Runner CONTINUES. Registration must never crash-loop the Runner: the catalog rows from the previous start (or the
//     migration) remain, and the next start converges them. State is left as Failed so a health check or a test can see it.
//   * A NON-TRANSIENT failure (an invalid manifest, a connector type with no runtime in this process, a manifest missing for a
//     runtime connector) is logged at Error immediately, never retried, and the other connectors still register.
// The first pass runs inside StartAsync, ahead of the DTF worker (registered after this service), so a healthy start has its
// catalog current before any run is dequeued; the bounded retry keeps a broken database from holding the start up for long.
// No connector is constructed and no external call is made here; each registration is one short database transaction.

using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>How the startup registration ended.</summary>
public enum ConnectorCatalogRegistrationState
{
    /// <summary>Registration has not run yet.</summary>
    NotRun = 0,

    /// <summary>Every runtime connector registered (inserted, updated or already current).</summary>
    Succeeded = 1,

    /// <summary>At least one connector could not be registered; the Runner continued. See the Error log.</summary>
    Failed = 2
}

/// <summary>Registers the Runner's runtime connectors in the catalog at start, with bounded retry and no crash-loop.</summary>
public sealed class ConnectorCatalogRegistrationHostedService : IHostedService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly IConnectorDefinitionSource _definitionSource;
    private readonly ConnectorCatalogRegistrationOptions _options;
    private readonly ILogger<ConnectorCatalogRegistrationHostedService> _logger;
    private readonly Dictionary<string, ConnectorRegistrationResult> _results = new(StringComparer.Ordinal);
    private readonly HashSet<string> _optionalTypes;

    /// <summary>Creates the service.</summary>
    /// <param name="scopeFactory">Creates a scope per attempt (the registration service and its DbContext are scoped).</param>
    /// <param name="connectorRegistry">The in-process registry of constructible connectors.</param>
    /// <param name="definitionSource">The shipped connector definitions (manifests).</param>
    /// <param name="options">Retry settings.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    /// <param name="optionalTypes">Connector types this Runner may legitimately not run (the Browser engine, which is off by default): a manifest of such a type that the registry does not report is skipped with an Information line instead of failing the registration.</param>
    public ConnectorCatalogRegistrationHostedService(
        IServiceScopeFactory scopeFactory,
        IConnectorRegistry connectorRegistry,
        IConnectorDefinitionSource definitionSource,
        IOptions<ConnectorCatalogRegistrationOptions> options,
        ILogger<ConnectorCatalogRegistrationHostedService> logger,
        IEnumerable<OptionalConnectorType>? optionalTypes = null)
    {
        _optionalTypes = (optionalTypes ?? Array.Empty<OptionalConnectorType>()).Select(t => t.ConnectorType).ToHashSet(StringComparer.Ordinal);
        _scopeFactory = scopeFactory;
        _connectorRegistry = connectorRegistry;
        _definitionSource = definitionSource;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>How the registration ended (NotRun before StartAsync completes).</summary>
    public ConnectorCatalogRegistrationState State { get; private set; } = ConnectorCatalogRegistrationState.NotRun;

    /// <summary>The result of each connector's registration that succeeded, by connector type.</summary>
    public IReadOnlyDictionary<string, ConnectorRegistrationResult> Results => _results;

    /// <summary>Runs the registration once at host start.</summary>
    /// <param name="cancellationToken">Host start cancellation.</param>
    /// <returns>A task that completes when every connector has been registered or given up on; it never throws except when cancelled.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Load the shipped definitions. An invalid manifest is logged at Error and ends registration as Failed (nothing to register).
    /// 2. For every runtime connector type this process can construct that has no definition, log an Error: it cannot be registered.
    /// 3. Register each definition through <see cref="RegisterWithRetryAsync"/>; one connector failing does not stop the others.
    /// 4. Set State to Succeeded only when every definition registered.
    /// </remarks>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var failed = false;
        IReadOnlyList<ConnectorDefinition> definitions;
        try
        {
            definitions = _definitionSource.GetDefinitions();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Connector catalog registration skipped: the connector manifests could not be loaded. The Runner continues; the catalog keeps its previous rows.");
            State = ConnectorCatalogRegistrationState.Failed;
            return;
        }

        var defined = definitions.Select(d => d.ConnectorType).ToHashSet(StringComparer.Ordinal);
        foreach (var runtimeType in _connectorRegistry.GetRegisteredConnectorTypes().Where(t => !defined.Contains(t)))
        {
            _logger.LogError(
                "Runtime connector {ConnectorType} has no manifest, so it was not registered in the connector catalog. Add Manifests/{ConnectorType}.connector.json.",
                runtimeType, runtimeType);
            failed = true;
        }

        var registered = _connectorRegistry.GetRegisteredConnectorTypes();
        foreach (var definition in definitions)
        {
            if (_optionalTypes.Contains(definition.ConnectorType) && !registered.Contains(definition.ConnectorType))
            {
                // An optional engine (the Browser engine) that this Runner does not run: its catalog rows stay exactly as they are.
                _logger.LogInformation("Connector {ConnectorType} is not run by this Runner, so its catalog rows are left unchanged.", definition.ConnectorType);
                continue;
            }

            if (!await RegisterWithRetryAsync(definition, cancellationToken).ConfigureAwait(false))
            {
                failed = true;
            }
        }

        State = failed ? ConnectorCatalogRegistrationState.Failed : ConnectorCatalogRegistrationState.Succeeded;
    }

    /// <summary>Nothing to stop: registration completes inside <see cref="StartAsync"/>.</summary>
    /// <param name="cancellationToken">Host stop cancellation.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Registers one definition, retrying only transient failures a bounded number of times.</summary>
    /// <param name="definition">The definition to register.</param>
    /// <param name="cancellationToken">Cancellation of the wait and the database calls.</param>
    /// <returns>True when registered; false when given up on (already logged at Error).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Create a scope and call IConnectorRegistrationService.RegisterAsync (one short transaction, no external call inside).
    /// 2. On success record the result and return true.
    /// 3. On a transient failure (SqlException, DbUpdateException, TimeoutException, or one wrapping them) log a warning and wait
    ///    InitialDelaySeconds doubled per attempt, capped at 30 seconds; after MaxAttempts log an Error and return false.
    /// 4. On any other failure (no runtime for the type, invalid input) log an Error at once and return false.
    /// </remarks>
    private async Task<bool> RegisterWithRetryAsync(ConnectorDefinition definition, CancellationToken cancellationToken)
    {
        var attempts = Math.Max(1, _options.MaxAttempts);
        var delay = TimeSpan.FromSeconds(Math.Max(0, _options.InitialDelaySeconds));
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IConnectorRegistrationService>();
                var result = await service.RegisterAsync(definition, cancellationToken).ConfigureAwait(false);
                _results[definition.ConnectorType] = result;
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                if (attempt == attempts)
                {
                    _logger.LogError(
                        ex, "Connector {ConnectorType} could not be registered in the catalog after {Attempts} attempts. The Runner continues; the catalog keeps its previous rows.",
                        definition.ConnectorType, attempts);
                    return false;
                }

                _logger.LogWarning(
                    ex, "Connector {ConnectorType} registration attempt {Attempt} of {Attempts} failed; retrying in {DelaySeconds}s.",
                    definition.ConnectorType, attempt, attempts, delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromSeconds(Math.Min(30, Math.Max(1, delay.TotalSeconds * 2)));
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Connector {ConnectorType} was not registered in the catalog: {Reason}",
                    definition.ConnectorType, ex.Message);
                return false;
            }
        }

        return false;
    }

    /// <summary>Gets whether a failure is the kind that can pass on retry (the database was unreachable or the write failed).</summary>
    /// <param name="exception">The failure.</param>
    /// <returns>True for SQL, EF update and timeout failures, directly or as an inner exception.</returns>
    private static bool IsTransient(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException or DbUpdateException or TimeoutException)
            {
                return true;
            }
        }

        return false;
    }
}
