// File: DevTableReadCommand.cs
// A DEVELOPMENT-ONLY operator switch of the Runner host for trying the file.read_table node on a real CSV or .xlsx file (build-tabular-file-reading T3, control TF-C22). It exists because no
// upload route or intake path puts a table file into the artifact store for a run yet. It is a close copy of DevDocumentReadCommand: an operator starts the Runner executable with the switch,
// using the same configuration the host itself uses, and the host does not start its worker loops in this mode.
//
//   --dev-read-table=<file.csv|file.xlsx> --run=<runId> [--sheet=<name>] [--header-row=<n>]
//
// Steps: the file is read by the OPERATOR's command line (a path is never taken from a request); it must be at most 16 MiB; the run's tenant is read from execution.RunHistory (never typed),
// the project from the run's own records; the file is written as an encrypted artifact of that run (content type application/octet-stream, like a browser download) through IArtifactWriter;
// then the SAME ReadTableNodeExecutor the workflow engine uses reads it (scoping, type and size gate, caps, deadline and Granted audit all apply; nothing is duplicated here) and the result
// is logged as counts and codes only.
//
// SAFETY: refused unless EnvironmentName is exactly "Development" (exit code 2, SE-T21); refuses a run that does not exist; writes only into that run's own scope; has no network access and
// opens no path other than the one file. NEVER logged: the path, the file name, a header, a sheet name, a value, the option values. Output goes through ILogger (NLog). Exit code: 0 the
// table was read, 1 the executor refused or failed (its code is logged), 2 bad arguments, not Development, no artifact backend or executor, no configured connection string (there is NO
// default database), or no run.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.LlmGateway.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Stores a CSV or xlsx file as a run's artifact and reads it through the file.read_table executor, for development.</summary>
public static class DevTableReadCommand
{
    /// <summary>The switch that names the file.</summary>
    public const string FileSwitch = "--dev-read-table=";

    private const string RunSwitch = "--run=";
    private const string SheetSwitch = "--sheet=";
    private const string HeaderRowSwitch = "--header-row=";
    private const string NodeId = "dev-read-table";
    private const long MaxFileBytes = 16L * 1024 * 1024;

    /// <summary>Whether the command line asks for this mode.</summary>
    /// <param name="args">The process arguments.</param>
    /// <returns>True when the file switch is present.</returns>
    public static bool IsRequested(string[] args) => args.Any(a => a.StartsWith(FileSwitch, StringComparison.Ordinal));

    /// <summary>Runs the switch against a built host's services.</summary>
    /// <param name="services">The built host's services.</param>
    /// <param name="args">The process arguments.</param>
    /// <returns>The process exit code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse unless the environment is exactly Development, and unless the arguments, the file and the run are valid.
    /// 2. Look up the run's tenant and project from its own records.
    /// 3. Write the file as an encrypted octet-stream artifact of the run.
    /// 4. Run ReadTableNodeExecutor on it with a NodeContext of that run (ArtifactId, and Sheet or HeaderRow when given).
    /// 5. Log the artifact id and the counts or the error code, never a path, name, header, sheet name or value; return 0 only when the table was read.
    /// </remarks>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("DevTableRead");
        if (!string.Equals(services.GetRequiredService<IHostEnvironment>().EnvironmentName, "Development", StringComparison.Ordinal))
        {
            logger.LogError("--dev-read-table runs only in the Development environment.");
            return 2;
        }

        var path = args.First(a => a.StartsWith(FileSwitch, StringComparison.Ordinal))[FileSwitch.Length..];
        var runText = args.FirstOrDefault(a => a.StartsWith(RunSwitch, StringComparison.Ordinal))?[RunSwitch.Length..];
        var sheet = args.FirstOrDefault(a => a.StartsWith(SheetSwitch, StringComparison.Ordinal))?[SheetSwitch.Length..];
        var headerText = args.FirstOrDefault(a => a.StartsWith(HeaderRowSwitch, StringComparison.Ordinal))?[HeaderRowSwitch.Length..];
        if (!Guid.TryParse(runText, out var runId) || runId == Guid.Empty || (headerText is not null && !(int.TryParse(headerText, out var header) && header is >= 0 and <= 100)))
        {
            logger.LogError("Usage: --dev-read-table=<file.csv|file.xlsx> --run=<runId> [--sheet=<name>] [--header-row=<0-100>].");
            return 2;
        }

        var writer = services.GetService<IArtifactWriter>();
        var executor = services.GetServices<INodeExecutor>().OfType<ReadTableNodeExecutor>().FirstOrDefault();
        if (writer is null || executor is null || !File.Exists(path))
        {
            logger.LogError("No artifact backend is configured (Artifacts:Backend), or the file does not exist.");
            return 2;
        }

        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes)
        {
            logger.LogError("The file is larger than {Limit} bytes.", MaxFileBytes);
            return 2;
        }

        var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString("AgentRunner");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            logger.LogError("No connection string ConnectionStrings:AgentRunner is configured; this switch never falls back to a default database.");
            return 2;
        }

        var tenantId = await FindTenantAsync(connectionString, runId).ConfigureAwait(false);
        if (tenantId is null)
        {
            logger.LogError("Run {RunId} does not exist in this database.", runId);
            return 2;
        }

        var attribution = await services.GetRequiredService<IRunAttributionReader>().GetAsync(tenantId.Value, runId, CancellationToken.None).ConfigureAwait(false);
        var written = await writer.WriteAsync(
            new ArtifactWriteRequest(tenantId.Value, attribution.ProjectId, runId, NodeKey.FromNodeId(NodeId), null, 1, bytes, ArtifactContentTypes.OctetStream), CancellationToken.None).ConfigureAwait(false);
        if (written.ArtifactId is not { } artifactId)
        {
            logger.LogError("The artifact could not be stored: {Code}.", written.UnavailableCode);
            return 2;
        }

        logger.LogInformation("Stored the file as artifact {ArtifactId} of run {RunId} ({Bytes} bytes). Use it as ArtifactId of a Read table step that runs as that run.", artifactId, runId, bytes.Length);
        var properties = new Dictionary<string, string> { ["ArtifactId"] = artifactId.ToString("D") };
        if (!string.IsNullOrWhiteSpace(sheet))
        {
            properties["Sheet"] = sheet;
        }

        if (headerText is not null)
        {
            properties["HeaderRow"] = headerText;
        }

        var context = new NodeContext(runId, tenantId.Value, NodeId, ReadTableNodeExecutor.NodeType, properties, 1, null, null);
        var result = await executor.ExecuteAsync(context, CancellationToken.None).ConfigureAwait(false);
        if (result.Status != NodeExecutionStatus.Succeeded)
        {
            logger.LogWarning("file.read_table refused or failed with {Code}.", ErrorCodeOf(result.OutputPayloadJson));
            return 1;
        }

        // The summary is fixed text holding the row and column counts, the format and the truncated flag only.
        logger.LogInformation("file.read_table succeeded: {Summary}", result.OutputSummary);
        return 0;
    }

    /// <summary>Reads the stable error code from a failed node result's output.</summary>
    /// <param name="outputJson">The failure output {errorCode,row?,column?}.</param>
    /// <returns>The code, or UNKNOWN when it cannot be read.</returns>
    /// <remarks>Steps: parse the output defensively; return its errorCode text; never the error message (which can name a sheet or column).</remarks>
    private static string ErrorCodeOf(string? outputJson)
    {
        try
        {
            using var document = JsonDocument.Parse(outputJson ?? "{}");
            return document.RootElement.TryGetProperty("errorCode", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() ?? "UNKNOWN" : "UNKNOWN";
        }
        catch (JsonException)
        {
            return "UNKNOWN";
        }
    }

    /// <summary>Reads a run's tenant from its own record.</summary>
    /// <param name="connectionString">The Runner's connection string.</param>
    /// <param name="runId">The run.</param>
    /// <returns>The tenant, or null when the run does not exist.</returns>
    /// <remarks>Steps: one parameterized SELECT on execution.RunHistory by run id.</remarks>
    private static async Task<Guid?> FindTenantAsync(string connectionString, Guid runId)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TenantId FROM execution.RunHistory WHERE RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        return await command.ExecuteScalarAsync().ConfigureAwait(false) is Guid tenant ? tenant : null;
    }
}
