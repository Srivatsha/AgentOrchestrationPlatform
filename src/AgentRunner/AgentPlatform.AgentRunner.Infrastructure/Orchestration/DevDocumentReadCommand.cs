// File: DevDocumentReadCommand.cs
// A DEVELOPMENT-ONLY operator switch of the Runner host for trying the read_document operation on a real PDF (build-pdf-document-reading). It exists because
// no intake path puts a PDF into the artifact store yet (email intake is a later chunk). It is the smallest safe seam: an operator starts the Runner
// executable with the switch, using the same configuration (artifact backend and key-encryption keys, connection string, document-reading limits) the host
// itself uses, and the host does not start its worker loops in this mode.
//
//   --dev-read-document=<file.pdf> --run=<runId> [--tool-version=<toolVersionId>]
//
// Steps: the file is read by the OPERATOR's command line (a path is never taken from a request or a tool argument); it must be at most 16 MiB and start with
// "%PDF-"; the run's tenant is read from execution.RunHistory (never typed), the project from the run's own records; the PDF is written as an encrypted
// artifact of that run through IArtifactWriter (the same writer the Runner uses); then ReadDocumentRuntime reads it exactly as a tool call would, and the
// result is logged as counts and codes only (status, pages, characters and tables per page; never page text or metadata values). The artifact id is
// logged so it can be used as the artifactId of a tool call that runs as that run.
//
// SAFETY: refused unless the host environment is Development (exit code 2); refuses a run that does not exist; writes only into that run's own scope;
// has no network access and opens no path other than the one file. Output goes through NLog. Exit code: 0 the document was read, 1 it was refused or failed
// (the code is logged), 2 bad arguments, not Development, no artifact backend, no configured connection string (there is NO default database), or no run.

using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Stores a PDF as a run's artifact and reads it through the document runtime, for development.</summary>
public static class DevDocumentReadCommand
{
    /// <summary>The switch that names the PDF file.</summary>
    public const string FileSwitch = "--dev-read-document=";

    private const string RunSwitch = "--run=";
    private const string ToolVersionSwitch = "--tool-version=";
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
    /// 1. Refuse unless the environment is Development, and unless the arguments, the file and the run are valid.
    /// 2. Look up the run's tenant and project from its own records, and a Documents tool version of that tenant (the one given, else the newest Published).
    /// 3. Write the file as an encrypted artifact of the run, then run ReadDocumentRuntime on it as a tool call would.
    /// 4. Log the artifact id and the counts of the result, never its text; return 0 only when the document was read.
    /// </remarks>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("DevDocumentRead");
        if (!services.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            logger.LogError("--dev-read-document runs only in the Development environment.");
            return 2;
        }

        var path = args.First(a => a.StartsWith(FileSwitch, StringComparison.Ordinal))[FileSwitch.Length..];
        var runText = args.FirstOrDefault(a => a.StartsWith(RunSwitch, StringComparison.Ordinal))?[RunSwitch.Length..];
        var toolText = args.FirstOrDefault(a => a.StartsWith(ToolVersionSwitch, StringComparison.Ordinal))?[ToolVersionSwitch.Length..];
        if (!Guid.TryParse(runText, out var runId) || runId == Guid.Empty || (toolText is not null && !Guid.TryParse(toolText, out _)))
        {
            logger.LogError("Usage: --dev-read-document=<file.pdf> --run=<runId> [--tool-version=<toolVersionId>].");
            return 2;
        }

        var writer = services.GetService<IArtifactWriter>();
        var runtime = services.GetService<ReadDocumentRuntime>();
        if (writer is null || runtime is null || !File.Exists(path))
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
        if (bytes.Length < 5 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F' || bytes[4] != '-')
        {
            logger.LogError("The file does not start with the PDF signature.");
            return 2;
        }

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

        var toolVersionId = await FindToolVersionAsync(connectionString, tenantId.Value, toolText is null ? null : Guid.Parse(toolText)).ConfigureAwait(false);
        if (toolVersionId is null)
        {
            logger.LogError("No Published Documents tool of this tenant was found. Create and publish one in Agent Hub first, or pass --tool-version.");
            return 2;
        }

        var attribution = await services.GetRequiredService<IRunAttributionReader>().GetAsync(tenantId.Value, runId, CancellationToken.None).ConfigureAwait(false);
        var written = await writer.WriteAsync(
            new ArtifactWriteRequest(tenantId.Value, attribution.ProjectId, runId, NodeKey.FromNodeId("dev-read-document"), null, 1, bytes), CancellationToken.None).ConfigureAwait(false);
        if (written.ArtifactId is not { } artifactId)
        {
            logger.LogError("The artifact could not be stored: {Code}.", written.UnavailableCode);
            return 2;
        }

        logger.LogInformation("Stored the document as artifact {ArtifactId} of run {RunId} ({Bytes} bytes). Use it as artifactId in a tool call that runs as that run.", artifactId, runId, bytes.Length);
        var outcome = await runtime.ReadAsync(
            new ReadDocumentCall(tenantId.Value, runId, "dev-read-document", toolVersionId.Value, "{\"artifactId\":\"" + artifactId.ToString("D") + "\"}"), CancellationToken.None).ConfigureAwait(false);
        if (!outcome.IsOk)
        {
            logger.LogWarning("read_document refused or failed with {Code}.", outcome.ErrorCode);
            return 1;
        }

        using var result = JsonDocument.Parse(outcome.ResultJson!);
        var document = result.RootElement.GetProperty("document");
        logger.LogInformation(
            "read_document status {Status}: {PagesRead} of {PageCount} page(s), truncated={Truncated}, {Records} record(s), stored result artifact {ResultArtifact}.",
            document.GetProperty("status").GetString(), document.GetProperty("pagesRead").GetInt32(), document.GetProperty("pageCount").GetInt32(),
            document.GetProperty("truncated").GetBoolean(), result.RootElement.GetProperty("rowCount").GetInt32(),
            result.RootElement.TryGetProperty("artifactId", out var stored) && stored.ValueKind == JsonValueKind.String ? stored.GetString() : "none");
        var pageRecords = result.RootElement.TryGetProperty("records", out var records) ? records : result.RootElement.GetProperty("sample");
        foreach (var page in pageRecords.EnumerateArray())
        {
            logger.LogInformation(
                "Page {Page}: hasText={HasText}, {Chars} character(s), {Tables} table(s).",
                page.GetProperty("page").GetInt32(), page.GetProperty("hasText").GetBoolean(), page.GetProperty("charCount").GetInt32(), page.GetProperty("tables").GetArrayLength());
        }

        return 0;
    }

    /// <summary>Reads a run's tenant from its own record.</summary>
    /// <param name="connectionString">The Runner's connection string.</param>
    /// <param name="runId">The run.</param>
    /// <returns>The tenant, or null when the run does not exist.</returns>
    private static async Task<Guid?> FindTenantAsync(string connectionString, Guid runId)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TenantId FROM execution.RunHistory WHERE RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        return await command.ExecuteScalarAsync().ConfigureAwait(false) is Guid tenant ? tenant : null;
    }

    /// <summary>Finds a Published Documents tool version of the tenant (the named one, else the newest).</summary>
    /// <param name="connectionString">The Runner's connection string.</param>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="named">A tool version id from the command line, or null.</param>
    /// <returns>The tool version id, or null when there is none.</returns>
    private static async Task<Guid?> FindToolVersionAsync(string connectionString, Guid tenantId, Guid? named)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT TOP 1 tv.ToolVersionId
            FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
            WHERE t.TenantId = @T AND tv.ConnectorType = N'Documents' AND tv.Status = N'Published' AND (@V IS NULL OR tv.ToolVersionId = @V)
            ORDER BY tv.PublishedAt DESC;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@V", (object?)named ?? DBNull.Value);
        return await command.ExecuteScalarAsync().ConfigureAwait(false) is Guid version ? version : null;
    }
}
