// File: AgentKindAdapterStartupCheck.cs
// build-agents-as-tools (queue step 17.1b-1; the HasRuntime pattern of ConnectorOperationRule). At Runner start-up, every row of ref.AgentKinds that is Available must have an agent-call adapter registered
// (Reasoning: the Local adapter). The list of kinds is data; only "what can execute" is code, so a data row switched to Available without an adapter would let an agent be built that no Runner can call. This check
// refuses to start the host in that case (a configuration error, not a runtime condition). When the table cannot be read (the database is down or not yet migrated) the check logs a warning and lets the host start:
// a call to an agent whose kind has no adapter is refused at run time (AGENT_KIND_NOT_AVAILABLE), so nothing runs unchecked. The same check runs as a unit test against the real ref table.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Fails start-up when an Available agent kind has no adapter.</summary>
public sealed class AgentKindAdapterStartupCheck : IHostedService
{
    private readonly IAgentKindReader _kinds;
    private readonly AgentCallTransportRegistry _transports;
    private readonly ILogger<AgentKindAdapterStartupCheck> _logger;

    /// <summary>Creates the check.</summary>
    /// <param name="kinds">Reads ref.AgentKinds.</param>
    /// <param name="transports">The adapters by Kind.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    public AgentKindAdapterStartupCheck(IAgentKindReader kinds, AgentCallTransportRegistry transports, ILogger<AgentKindAdapterStartupCheck> logger)
    {
        _kinds = kinds;
        _transports = transports;
        _logger = logger;
    }

    /// <summary>Lists the available kinds that cannot be called: no adapter, or no runtime.</summary>
    /// <param name="kinds">The rows of ref.AgentKinds.</param>
    /// <param name="transports">The adapters by Kind.</param>
    /// <returns>The kind codes that are Available but have no adapter or no runtime (must be empty).</returns>
    public static IReadOnlyList<string> Missing(IEnumerable<AgentKindInfo> kinds, AgentCallTransportRegistry transports)
    {
        var rows = kinds.ToList();
        return transports.AvailableWithoutAdapter(rows).Union(AgentKinds.AvailableWithoutRuntime(rows), StringComparer.Ordinal).ToList();
    }

    /// <summary>Runs the check.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>A task that completes when the check passed.</returns>
    /// <exception cref="InvalidOperationException">An Available kind has no adapter (the message names the kind codes).</exception>
    /// <remarks>Steps: read the kind rows (a read failure is logged and the host starts); throw when any Available row lacks an adapter or a runtime; otherwise log the adapters in place.</remarks>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<AgentKindInfo> rows;
        try
        {
            rows = await _kinds.ListAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The agent kinds could not be read at start-up ({ExceptionType}); an agent call to a kind without an adapter is refused at run time.", ex.GetType().Name);
            return;
        }

        var missing = Missing(rows, _transports);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException("These available agent kinds have no agent-call adapter: " + string.Join(", ", missing) + ".");
        }

        _logger.LogInformation("Agent-call adapters in place for the available agent kinds: {Kinds}.", string.Join(", ", _transports.Kinds));
    }

    /// <summary>Nothing to stop.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
