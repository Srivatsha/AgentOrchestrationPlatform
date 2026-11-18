// File: Program.cs
// Composition root and entire implementation of the data-model migration
// runner. This tool has no Domain/Application/Infrastructure split - per the
// chunk's own brief, forcing that layering onto "run these embedded .sql
// scripts against SQL Server in order" would be artificial: there is no
// business logic here, only argument parsing and DbUp wiring, so it stays a
// single well-documented console project instead of an unnecessary four-project
// skeleton with three near-empty projects.

using System.Reflection;
using DbUp;
using DbUp.Engine.Output;
using Microsoft.Extensions.Logging;
using NLog.Extensions.Logging;

namespace AgentPlatform.DataModel.Migrations;

/// <summary>
/// Entry point and static helpers for the data-model migration runner.
/// </summary>
/// <remarks>
/// This console app has one job: apply the nine-schema DDL (and, optionally,
/// the local-dev seed fixtures) in <c>Scripts/Schema</c> and
/// <c>Scripts/DevSeed</c> against a real SQL Server database, using DbUp for
/// script tracking so re-running the tool against an already-migrated
/// database is a no-op rather than an error.
/// </remarks>
public static class Program
{
    /// <summary>
    /// Default connection string used when no
    /// <c>AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING</c> environment variable is
    /// set: the local <c>.\SRI</c> SQL Server instance's <c>AgentPlatformDev</c>
    /// database (the same database build-walking-skeleton's DTF schema
    /// already lives in), using Windows integrated auth.
    /// </summary>
    private const string DefaultConnectionString =
        @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>
    /// Runs the migration tool: applies the schema DDL, and additionally the
    /// local-dev seed fixtures if <c>--seed</c> is passed on the command line.
    /// </summary>
    /// <param name="args">
    /// Command-line arguments. Recognized: <c>--seed</c> (also apply
    /// <c>Scripts/DevSeed</c> after the schema scripts succeed) and
    /// <c>--connection-string &lt;value&gt;</c> (override the connection
    /// string instead of the environment variable/default).
    /// </param>
    /// <returns>
    /// Process exit code: 0 if every requested script set applied cleanly
    /// (or help was printed), 1 if any script set failed, 2 for an unknown
    /// argument.
    /// </returns>
    /// <remarks>
    /// Steps:
    /// 1. Wire NLog as the logging provider per the solution-wide Logging
    ///    convention (never <c>Console.WriteLine</c> or the bare
    ///    <c>AddConsole()</c> provider).
    /// 1a. If help was asked for, log the usage and stop before touching any
    ///    database; if any argument is not recognized, log it with the usage
    ///    and stop (exit 2). Added 2026-11-15: an agent ran <c>--help</c>,
    ///    which used to be ignored, and migrated the default database.
    /// 2. Resolve the connection string via <see cref="ResolveConnectionString"/>.
    /// 3. Ensure the target database exists (a no-op for the shared
    ///    <c>AgentPlatformDev</c> dev database, which already exists).
    /// 4. Apply every script under <c>Scripts/Schema/</c> via
    ///    <see cref="RunScriptSet"/>, journaled to
    ///    <c>dbo.SchemaMigrationsJournal</c>.
    /// 5. If <c>--seed</c> was passed and step 4 succeeded, apply every
    ///    script under <c>Scripts/DevSeed/</c> via a second, independently
    ///    idempotent journal (<c>dbo.DevSeedMigrationsJournal</c>).
    /// 6. Return 0 only if every attempted script set succeeded; log and
    ///    return 1 otherwise.
    /// </remarks>
    public static int Main(string[] args)
    {
        using var loggerFactory = LoggerFactory.Create(logging =>
        {
            logging.ClearProviders();
            logging.AddNLog();
        });
        var logger = loggerFactory.CreateLogger("AgentPlatform.DataModel.Migrations");
        var upgradeLog = new UpgradeLogAdapter(logger);

        if (args.Any(a => a is "--help" or "-h" or "-?" or "/?"))
        {
            logger.LogInformation("{Usage}", UsageText);
            return 0;
        }

        var unknown = FindUnknownArguments(args);
        if (unknown.Count > 0)
        {
            logger.LogError("Unknown argument(s): {Arguments}. Nothing was migrated. {Usage}", string.Join(" ", unknown), UsageText);
            return 2;
        }

        var connectionString = ResolveConnectionString(args);
        var assembly = Assembly.GetExecutingAssembly();

        logger.LogInformation("Ensuring target database exists.");
        EnsureDatabase.For.SqlDatabase(connectionString, upgradeLog);

        logger.LogInformation("Applying schema migration scripts.");
        var schemaSucceeded = RunScriptSet(
            connectionString,
            assembly,
            scriptNameFilter: name => name.Contains(".Scripts.Schema."),
            journalTable: "SchemaMigrationsJournal",
            upgradeLog: upgradeLog,
            logger: logger);

        if (!schemaSucceeded)
        {
            return 1;
        }

        if (!args.Contains("--seed"))
        {
            logger.LogInformation("--seed not requested; dev fixture data was not applied.");
            return 0;
        }

        logger.LogInformation("Applying local-development seed scripts.");
        var seedSucceeded = RunScriptSet(
            connectionString,
            assembly,
            scriptNameFilter: name => name.Contains(".Scripts.DevSeed."),
            journalTable: "DevSeedMigrationsJournal",
            upgradeLog: upgradeLog,
            logger: logger);

        return seedSucceeded ? 0 : 1;
    }

    /// <summary>Usage text logged for <c>--help</c> and alongside an unknown-argument error.</summary>
    private const string UsageText =
        "Usage: dotnet run --project src/DataModel/AgentPlatform.DataModel.Migrations -- [--connection-string <value>] [--seed]. " +
        "Without --connection-string the AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING variable is used, else the local AgentPlatformDev database. " +
        "Build agents must always pass --connection-string for their own database.";

    /// <summary>Returns every argument the tool does not recognize (anything but <c>--seed</c> and <c>--connection-string &lt;value&gt;</c>).</summary>
    /// <param name="args">The process's command-line arguments.</param>
    /// <returns>The unrecognized arguments, in order; empty when all are known.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk the arguments; accept <c>--seed</c>.
    /// 2. Accept <c>--connection-string</c> together with the value that follows it, skipping that value.
    /// 3. Collect anything else, including a <c>--connection-string</c> with no value.
    /// </remarks>
    private static List<string> FindUnknownArguments(string[] args)
    {
        var unknown = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--seed")
            {
                continue;
            }

            if (args[i] == "--connection-string" && i + 1 < args.Length)
            {
                i++;
                continue;
            }

            unknown.Add(args[i]);
        }

        return unknown;
    }

    /// <summary>
    /// Resolves the SQL Server connection string to migrate, in priority
    /// order: an explicit <c>--connection-string</c> command-line argument,
    /// then the <c>AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING</c> environment
    /// variable, then <see cref="DefaultConnectionString"/>.
    /// </summary>
    /// <param name="args">The process's command-line arguments.</param>
    /// <returns>The connection string to use.</returns>
    private static string ResolveConnectionString(string[] args)
    {
        var flagIndex = Array.IndexOf(args, "--connection-string");
        if (flagIndex >= 0 && flagIndex + 1 < args.Length)
        {
            return args[flagIndex + 1];
        }

        var fromEnvironment = Environment.GetEnvironmentVariable("AGENTPLATFORM_DATAMODEL_CONNECTIONSTRING");
        return string.IsNullOrWhiteSpace(fromEnvironment) ? DefaultConnectionString : fromEnvironment;
    }

    /// <summary>
    /// Builds and runs one DbUp upgrader over a subset of the assembly's
    /// embedded <c>.sql</c> scripts, tracked in its own journal table.
    /// </summary>
    /// <param name="connectionString">The database to migrate.</param>
    /// <param name="assembly">The assembly the scripts are embedded in.</param>
    /// <param name="scriptNameFilter">
    /// Selects which embedded resource names belong to this script set (e.g.
    /// only those under <c>Scripts/Schema/</c>).
    /// </param>
    /// <param name="journalTable">
    /// The <c>dbo</c>-schema table DbUp uses to record which scripts in this
    /// set have already run - a separate table per script set is what makes
    /// the schema and dev-seed script sets independently idempotent.
    /// </param>
    /// <param name="upgradeLog">Where DbUp's own progress output is routed.</param>
    /// <param name="logger">Used to log the final pass/fail outcome.</param>
    /// <returns><see langword="true"/> if every pending script applied without error.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Configure a DbUp upgrader against the embedded scripts matching
    ///    <paramref name="scriptNameFilter"/>, sorted by DbUp's default
    ///    (alphabetical) ordering - this is why every script file is named
    ///    with a numeric prefix.
    /// 2. Run each pending script in its own transaction
    ///    (<c>WithTransactionPerScript</c>), so one script's failure never
    ///    leaves a different, already-applied script half-committed.
    /// 3. Perform the upgrade. DbUp's own journal table means a script
    ///    already recorded as applied is skipped entirely on a re-run - this
    ///    is the mechanism that satisfies this chunk's "re-running the
    ///    migration is a no-op, not an error" requirement.
    /// 4. Log and return the result's success flag.
    /// </remarks>
    private static bool RunScriptSet(
        string connectionString,
        Assembly assembly,
        Func<string, bool> scriptNameFilter,
        string journalTable,
        IUpgradeLog upgradeLog,
        ILogger logger)
    {
        var upgrader =
            DeployChanges.To
                .SqlDatabase(connectionString)
                .WithScriptsEmbeddedInAssembly(assembly, scriptNameFilter)
                .JournalToSqlTable("dbo", journalTable)
                .WithTransactionPerScript()
                .LogTo(upgradeLog)
                .Build();

        var result = upgrader.PerformUpgrade();

        if (result.Successful)
        {
            logger.LogInformation("Script set journaled to dbo.{JournalTable} applied successfully.", journalTable);
        }
        else
        {
            logger.LogError(result.Error, "Script set journaled to dbo.{JournalTable} failed.", journalTable);
        }

        return result.Successful;
    }

    /// <summary>
    /// Adapts DbUp's own <see cref="IUpgradeLog"/> progress callback onto
    /// <see cref="ILogger"/>, so DbUp's script-by-script output is routed
    /// through NLog like every other log line in the solution rather than
    /// writing directly to the console, which the solution-wide Logging
    /// convention forbids.
    /// </summary>
    private sealed class UpgradeLogAdapter : IUpgradeLog
    {
        private readonly ILogger _logger;

        /// <summary>
        /// Creates the adapter around the logger every DbUp callback is
        /// routed to.
        /// </summary>
        /// <param name="logger">The destination logger.</param>
        public UpgradeLogAdapter(ILogger logger)
        {
            _logger = logger;
        }

        /// <summary>Routes DbUp's trace-level output to <see cref="LogLevel.Trace"/>.</summary>
        /// <param name="format">A composite format string, as DbUp supplies it.</param>
        /// <param name="args">Format arguments for <paramref name="format"/>.</param>
        public void LogTrace(string format, params object[] args) => _logger.LogTrace(format, args);

        /// <summary>Routes DbUp's debug-level output to <see cref="LogLevel.Debug"/>.</summary>
        /// <param name="format">A composite format string, as DbUp supplies it.</param>
        /// <param name="args">Format arguments for <paramref name="format"/>.</param>
        public void LogDebug(string format, params object[] args) => _logger.LogDebug(format, args);

        /// <summary>Routes DbUp's informational output to <see cref="LogLevel.Information"/>.</summary>
        /// <param name="format">A composite format string, as DbUp supplies it.</param>
        /// <param name="args">Format arguments for <paramref name="format"/>.</param>
        public void LogInformation(string format, params object[] args) => _logger.LogInformation(format, args);

        /// <summary>Routes DbUp's warning output to <see cref="LogLevel.Warning"/>.</summary>
        /// <param name="format">A composite format string, as DbUp supplies it.</param>
        /// <param name="args">Format arguments for <paramref name="format"/>.</param>
        public void LogWarning(string format, params object[] args) => _logger.LogWarning(format, args);

        /// <summary>Routes DbUp's error output (no exception) to <see cref="LogLevel.Error"/>.</summary>
        /// <param name="format">A composite format string, as DbUp supplies it.</param>
        /// <param name="args">Format arguments for <paramref name="format"/>.</param>
        public void LogError(string format, params object[] args) => _logger.LogError(format, args);

        /// <summary>Routes DbUp's error output (with an exception) to <see cref="LogLevel.Error"/>.</summary>
        /// <param name="ex">The exception DbUp caught while running a script.</param>
        /// <param name="format">A composite format string, as DbUp supplies it.</param>
        /// <param name="args">Format arguments for <paramref name="format"/>.</param>
        public void LogError(Exception ex, string format, params object[] args) => _logger.LogError(ex, format, args);
    }
}
