// File: RepairCommandLine.cs
// Parses and vets the run-status repair tool's arguments. The guards live here, in one small
// testable class, because the tool changes data: it must be impossible to point it at a database by
// accident. Dry run is the default; writing needs --apply AND --confirm-database naming the database
// the connection string actually targets; and the shared dev database needs an extra explicit flag
// (build-run-status-sync condition S3: the repair runs only where the owner has approved).

namespace AgentPlatform.WebApiGateway.RunStatusRepair;

using Microsoft.Data.SqlClient;

/// <summary>A vetted request to run the repair.</summary>
/// <param name="ConnectionString">The explicit connection string (there is no default and no environment fallback).</param>
/// <param name="Database">The database that connection string targets.</param>
/// <param name="Apply">True to write; false (the default) only reports.</param>
/// <param name="Max">The most actionable rows (engine shows a final status) to handle in one pass; still-running and no-instance rows are skipped without using it up.</param>
/// <param name="TaskHubName">The engine task hub name.</param>
/// <param name="SchemaName">The engine's SQL schema.</param>
public sealed record RepairCommand(string ConnectionString, string Database, bool Apply, int Max, string TaskHubName, string SchemaName);

/// <summary>Argument parsing for the repair tool.</summary>
public static class RepairCommandLine
{
    /// <summary>The shared development database, which needs <c>--allow-shared-database</c> to be written to.</summary>
    public const string SharedDevDatabase = "AgentPlatformDev";

    /// <summary>Usage text, logged when the arguments are refused.</summary>
    public const string Usage =
        "Usage: RunStatusRepair --connection-string <cs> [--apply --confirm-database <name> [--allow-shared-database]] [--max <n>] [--task-hub <name>] [--schema <name>]. " +
        "Without --apply nothing is written.";

    /// <summary>Parses and vets the arguments.</summary>
    /// <param name="args">The process arguments.</param>
    /// <param name="command">The vetted request when parsing succeeds.</param>
    /// <param name="error">Why the arguments were refused when parsing fails.</param>
    /// <returns><see langword="true"/> when the request may run.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Require an explicit --connection-string and extract the database it targets.
    /// 2. Read the optional flags; an unknown flag is refused rather than ignored.
    /// 3. For --apply, require --confirm-database to equal the targeted database, and, if that database
    ///    is the shared dev database, also --allow-shared-database.
    /// </remarks>
    public static bool TryParse(string[] args, out RepairCommand? command, out string? error)
    {
        command = null;
        string? connectionString = null, confirm = null;
        var apply = false;
        var allowShared = false;
        var max = 10_000;
        var taskHub = "AgentPlatform";
        var schema = "dt";

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--connection-string" when i + 1 < args.Length: connectionString = args[++i]; break;
                case "--confirm-database" when i + 1 < args.Length: confirm = args[++i]; break;
                case "--task-hub" when i + 1 < args.Length: taskHub = args[++i]; break;
                case "--schema" when i + 1 < args.Length: schema = args[++i]; break;
                case "--max" when i + 1 < args.Length && int.TryParse(args[i + 1], out var parsed) && parsed > 0: max = parsed; i++; break;
                case "--apply": apply = true; break;
                case "--allow-shared-database": allowShared = true; break;
                default:
                    error = $"Unrecognized or incomplete argument '{args[i]}'. {Usage}";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            error = $"--connection-string is required; the tool has no default database. {Usage}";
            return false;
        }

        string database;
        try
        {
            database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        }
        catch (ArgumentException)
        {
            error = "The connection string could not be parsed.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(database))
        {
            error = "The connection string must name a database (Database= or Initial Catalog=).";
            return false;
        }

        if (apply && !string.Equals(confirm, database, StringComparison.OrdinalIgnoreCase))
        {
            error = $"--apply needs --confirm-database {database} (the database the connection string targets).";
            return false;
        }

        if (apply && string.Equals(database, SharedDevDatabase, StringComparison.OrdinalIgnoreCase) && !allowShared)
        {
            error = $"{SharedDevDatabase} is the shared development database; --apply there also needs --allow-shared-database, and the owner's approval.";
            return false;
        }

        command = new RepairCommand(connectionString, database, apply, max, taskHub, schema);
        error = null;
        return true;
    }
}
