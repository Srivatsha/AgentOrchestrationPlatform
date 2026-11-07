// File: Program.cs
// Entry point of the one-off run-status repair (build-run-status-sync). It finds run rows stuck in a
// non-final status and moves them to the final status the Durable Task engine reports. DRY RUN BY
// DEFAULT, idempotent, and it reports every row it changes. Arguments are vetted by
// RepairCommandLine; read its header before pointing this at any database.
// Logging goes through NLog like every other host (never Console.WriteLine or AddConsole).

namespace AgentPlatform.WebApiGateway.RunStatusRepair;

using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence;

using DurableTask.Core;
using DurableTask.Core.Serializing;
using DurableTask.SqlServer;

using Microsoft.Extensions.Logging;

using Newtonsoft.Json;

using NLog.Extensions.Logging;

/// <summary>Hosts the repair.</summary>
public static class Program
{
    /// <summary>Runs the repair.</summary>
    /// <param name="args">See <see cref="RepairCommandLine.Usage"/>.</param>
    /// <returns>0 on success (including a dry run), 2 when the arguments were refused, 1 when a row could not be repaired.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Wire NLog and vet the arguments; refuse and exit 2 if they are unsafe.
    /// 2. Log the target (server and database) and the mode before doing anything.
    /// 3. Build the real collaborators: the SQL store, and the engine client behind the dispatcher
    ///    (the same mapping a single run read uses).
    /// 4. Run the repair service and log one summary line plus a line per row that was not left alone.
    /// </remarks>
    public static async Task<int> Main(string[] args)
    {
        using var loggerFactory = LoggerFactory.Create(logging =>
        {
            logging.ClearProviders();
            logging.AddNLog();
        });
        var logger = loggerFactory.CreateLogger("AgentPlatform.WebApiGateway.RunStatusRepair");

        if (!RepairCommandLine.TryParse(args, out var command, out var error))
        {
            logger.LogError("Refused: {Error}", error);
            return 2;
        }

        var server = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(command!.ConnectionString).DataSource;
        logger.LogInformation("Run status repair against database {Database} on {Server}; mode {Mode}.", command.Database, server, command.Apply ? "APPLY" : "dry run (nothing is written)");

        var settings = new SqlOrchestrationServiceSettings(command.ConnectionString, command.TaskHubName, command.SchemaName);
        var client = new TaskHubClient(
            new SqlOrchestrationService(settings),
            new JsonDataConverter(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None }));
        var store = new SqlRunStatusRepairStore(command.ConnectionString);
        var service = new RunStatusRepairService(store, new DurableTaskWorkflowRunDispatcher(client), store, loggerFactory.CreateLogger<RunStatusRepairService>());

        var report = await service.RunAsync(command.Apply, command.Max).ConfigureAwait(false);

        foreach (var entry in report.Entries.Where(e => e.Action is RepairAction.WouldUpdate or RepairAction.Updated or RepairAction.Error or RepairAction.AlreadyFinal))
        {
            logger.LogInformation("Run {RunId}: stored {Stored}, engine {Observed} -> {Action}.", entry.RunId, entry.StoredStatus, entry.ObservedStatus, entry.Action);
        }

        logger.LogInformation(
            "Considered {Total} non-final rows: {Updated} updated, {WouldUpdate} would be updated, {Still} still running, {NoInstance} without an engine instance, {AlreadyFinal} already final, {Errors} errors.",
            report.Entries.Count, report.Count(RepairAction.Updated), report.Count(RepairAction.WouldUpdate), report.Count(RepairAction.StillRunning),
            report.Count(RepairAction.NoEngineInstance), report.Count(RepairAction.AlreadyFinal), report.Count(RepairAction.Error));

        return report.Count(RepairAction.Error) > 0 ? 1 : 0;
    }
}
