// File: SpecImportWorker.cs
// The Runner side of "import a spec by URL" in the connection wizard (build-connection-wizard, connection-wizard.md section 5.4, control W16). The Platform API only INSERTS a Pending
// row of connectors.SpecImportJobs (tenant, requester, format, the URL) and later reads the result; it never fetches (C27). THIS worker, in the execution zone:
//   1. sweeps: a Running claim older than 2 minutes and a Pending row older than 5 minutes become Expired, and their source URL is cleared;
//   2. claims the oldest Pending row with UPDLOCK, READPAST (two Runners never take the same row) and marks it Running;
//   3. re-checks the URL (the same ImportUrlRule as the API: https, no userinfo or fragment, no signed or credentialed link, the platform's allowed ports and outbound host allow-list);
//   4. fetches the document with the definition engine's HTTP client: GET only, NO credential, no cookies, no proxy, no decompression, EVERY redirect refused, at most 2 MiB read
//      (then IMPORT_TOO_LARGE), 15 seconds in total, and only a document content type (else IMPORT_CONTENT_TYPE);
//   5. converts it in memory with the existing OFFLINE importer (its budgets and drops apply) and writes ONLY the importer's proposal (a draft manifest with the file's title, server
//      hint, auth type and warnings) and the skipped list: the raw document is never stored, and the source URL is set to NULL when the job finishes.
// The audit record runner.connector.fetch-completed carries the host only, the result code, the bytes read and credentialUsed = false. Logs carry the host and the code, never the
// path or query. No credential is ever requested for an import, whatever connection the job names.

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.Coordination.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Claims and runs Pending spec import jobs.</summary>
public sealed class SpecImportWorker
{
    /// <summary>The most bytes of a document the worker reads.</summary>
    public const int MaxDocumentBytes = IConnectorImporter.MaxContentCharacters;

    /// <summary>The whole fetch budget.</summary>
    public static readonly TimeSpan FetchBudget = TimeSpan.FromSeconds(15);

    private readonly string _connectionString;
    private readonly IHttpClientFactory _clients;
    private readonly IOutboundUrlAllowlistPolicy _policy;
    private readonly BaseUrlPolicy _baseUrlPolicy;
    private readonly IConnectorImporter _importer;
    private readonly ILogger<SpecImportWorker> _logger;
    private readonly IConnectorFetchAudit? _audit;
    private readonly string _instance = "runner-" + Environment.MachineName + "-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Creates the worker.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="clients">Supplies the definition engine's named client (redirects, decompression, proxy and cookies off; the SSRF-safe connect callback).</param>
    /// <param name="policy">The shared outbound SSRF policy (DNS and the private-address rule).</param>
    /// <param name="baseUrlPolicy">The platform URL policy (scheme tolerance, allowed ports, host allow-list).</param>
    /// <param name="importer">The offline OpenAPI and Postman parsers.</param>
    /// <param name="logger">Logger (host and code only).</param>
    /// <param name="audit">Records the finished fetch. Null skips it.</param>
    public SpecImportWorker(
        string connectionString, IHttpClientFactory clients, IOutboundUrlAllowlistPolicy policy, BaseUrlPolicy baseUrlPolicy, IConnectorImporter importer,
        ILogger<SpecImportWorker> logger, IConnectorFetchAudit? audit = null)
    {
        _connectionString = connectionString;
        _clients = clients;
        _policy = policy;
        _baseUrlPolicy = baseUrlPolicy;
        _importer = importer;
        _logger = logger;
        _audit = audit;
    }

    /// <summary>One claimed job: ids, the format and the (not yet trusted) URL.</summary>
    /// <param name="JobId">The job.</param>
    /// <param name="TenantId">The row's tenant.</param>
    /// <param name="Format">openapi or postman.</param>
    /// <param name="SourceUrl">The URL to fetch; validated again before use.</param>
    public sealed record Claim(Guid JobId, Guid TenantId, string Format, string? SourceUrl);

    /// <summary>The finished job: the outcome code (OK or a refusal), the proposal and skipped list as JSON, and the bytes read.</summary>
    private sealed record Outcome(string Code, string? ProposalJson, string? SkippedJson, int BytesRead);

    /// <summary>Sweeps stale rows, then claims and completes jobs until none is Pending.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of jobs completed.</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await SweepAsync(cancellationToken).ConfigureAwait(false);
        var done = 0;
        while (!cancellationToken.IsCancellationRequested && await ClaimAsync(cancellationToken).ConfigureAwait(false) is { } claim)
        {
            await CompleteAsync(claim, cancellationToken).ConfigureAwait(false);
            done++;
        }

        return done;
    }

    /// <summary>Expires stale claims and abandoned Pending rows and clears their source URL.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE connectors.SpecImportJobs SET Status = N'Expired', CompletedAt = SYSUTCDATETIME(), SourceUrl = NULL
WHERE (Status = N'Running' AND ClaimedAt < DATEADD(MINUTE, -2, SYSUTCDATETIME()))
   OR (Status = N'Pending' AND RequestedAt < DATEADD(MINUTE, -5, SYSUTCDATETIME()));";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Claims the oldest Pending job with UPDLOCK, READPAST so concurrent Runners never take the same row.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="onlyTenantId">Limits the claim to one tenant's rows (tests and diagnostics); null for every tenant, as the hosted service runs it.</param>
    /// <returns>The claim, or null when nothing is Pending.</returns>
    public async Task<Claim?> ClaimAsync(CancellationToken cancellationToken, Guid? onlyTenantId = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        // The table has a trigger, so the OUTPUT goes INTO a table variable (OUTPUT without INTO is refused on a table with an enabled trigger).
        command.CommandText = @"
DECLARE @claimed TABLE (JobId UNIQUEIDENTIFIER, TenantId UNIQUEIDENTIFIER, Format NVARCHAR(10), SourceUrl NVARCHAR(2048));
;WITH next AS (
    SELECT TOP (1) JobId, TenantId, Format, SourceUrl, Status, ClaimedAt, ClaimedBy
    FROM connectors.SpecImportJobs WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE Status = N'Pending' AND (@Only IS NULL OR TenantId = @Only) ORDER BY RequestedAt)
UPDATE next SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Who
OUTPUT inserted.JobId, inserted.TenantId, inserted.Format, inserted.SourceUrl INTO @claimed;
SELECT JobId, TenantId, Format, SourceUrl FROM @claimed;";
        command.Parameters.AddWithValue("@Who", _instance);
        command.Parameters.AddWithValue("@Only", (object?)onlyTenantId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new Claim(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    /// <summary>Fetches and converts one claimed job and writes the result.</summary>
    /// <param name="claim">The claimed job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Run the fetch (see <see cref="FetchAsync"/>); any unexpected exception becomes the generic IMPORT_FETCH_FAILED (type only in the log).
    /// 2. Write the result and set SourceUrl to NULL in the same statement: Completed with the proposal for OK, Failed with the outcome code otherwise.
    /// 3. Record the finished fetch (host only, code, bytes, credentialUsed false).
    /// </remarks>
    public async Task CompleteAsync(Claim claim, CancellationToken cancellationToken)
    {
        var host = ImportUrlRule.HostOnly(claim.SourceUrl);
        Outcome outcome;
        try
        {
            outcome = await FetchAsync(claim, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Spec import {JobId} failed unexpectedly ({FailureType}).", claim.JobId, ex.GetType().Name);
            outcome = new Outcome("IMPORT_FETCH_FAILED", null, null, 0);
        }

        _logger.LogInformation("Spec import {JobId} finished with {Code} (host {Host}).", claim.JobId, outcome.Code, host ?? "none");
        await WriteAsync(claim.JobId, outcome, cancellationToken).ConfigureAwait(false);
        if (_audit is not null)
        {
            await _audit.RecordAsync(new ConnectorFetchCompleted(claim.TenantId, "ImportByUrl", claim.JobId, host, outcome.Code, outcome.BytesRead, false), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Validates the URL, fetches the document under the outbound rules and converts it offline.</summary>
    /// <param name="claim">The claimed job.</param>
    /// <param name="cancellationToken">Cancellation of the worker.</param>
    /// <returns>The outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The URL rule again (signed links, scheme, userinfo, ports, host allow-list); then the shared outbound policy pre-flight (DNS, private addresses).
    /// 2. One GET with no credential and no cookies, 15 seconds in total. Every 3xx is REDIRECT_NOT_FOLLOWED (Location is never read); a non-2xx is IMPORT_HTTP_STATUS.
    /// 3. The content type must be on the document allow-list; the body is read through a 2 MiB bound (one extra byte tells whether it was longer).
    /// 4. The offline importer converts it; its refusal code becomes the outcome. Only the proposal and the skipped list are returned.
    /// </remarks>
    private async Task<Outcome> FetchAsync(Claim claim, CancellationToken cancellationToken)
    {
        if (ImportUrlRule.Check(claim.SourceUrl, _baseUrlPolicy) is { } refusal)
        {
            return new Outcome(refusal.Code, null, null, 0);
        }

        var uri = new Uri(claim.SourceUrl!);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(FetchBudget);
        var clock = Stopwatch.StartNew();
        byte[] data;
        try
        {
            await _policy.ValidateUrlAsync(uri, budget.Token).ConfigureAwait(false);
            using var message = new HttpRequestMessage(HttpMethod.Get, uri);
            message.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/yaml"));
            using var response = await _clients.CreateClient(HttpDefinitionEngine.HttpClientName)
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                return new Outcome(ImportUrlRule.RedirectCode, null, null, 0);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new Outcome("IMPORT_HTTP_STATUS", null, null, 0);
            }

            if (!ImportUrlRule.IsAllowedContentType(response.Content.Headers.ContentType?.MediaType))
            {
                return new Outcome(ImportUrlRule.ContentTypeCode, null, null, 0);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false);
            var (bytes, truncated) = await TestResponsePreview.ReadBoundedAsync(stream, MaxDocumentBytes, budget.Token).ConfigureAwait(false);
            if (truncated)
            {
                return new Outcome(ImportUrlRule.TooLargeCode, null, null, bytes.Length);
            }

            data = bytes;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Outcome("TIMEOUT", null, null, 0);
        }
        catch (UnauthorizedTargetException ex)
        {
            return new Outcome(Map(ex), null, null, 0);
        }
        catch (HttpRequestException ex)
        {
            return new Outcome(ex.InnerException is UnauthorizedTargetException target ? Map(target) : "CONNECT_FAILED", null, null, 0);
        }

        _logger.LogInformation("Spec import {JobId}: {Bytes} bytes fetched in {Elapsed} ms.", claim.JobId, data.Length, clock.ElapsedMilliseconds);
        return Convert(claim, data);
    }

    /// <summary>Converts the fetched bytes with the offline importer and builds the metadata-only proposal.</summary>
    private Outcome Convert(Claim claim, byte[] data)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(data);
        }
        catch (ArgumentException)
        {
            return new Outcome("IMPORT_NOT_TEXT", null, null, data.Length);
        }

        if (text.Length > IConnectorImporter.MaxContentCharacters)
        {
            return new Outcome(ImportUrlRule.TooLargeCode, null, null, data.Length);
        }

        ImportConversion conversion;
        try
        {
            conversion = string.Equals(claim.Format, "postman", StringComparison.Ordinal) ? _importer.FromPostman(text) : _importer.FromOpenApi(text);
        }
        catch (ImportRefusedException ex)
        {
            return new Outcome(ex.Code.Length <= 40 ? ex.Code : "IMPORT_REFUSED", null, null, data.Length);
        }

        using var proposal = new MemoryStream();
        using (var writer = new Utf8JsonWriter(proposal))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("manifest");
            using (var manifest = JsonDocument.Parse(conversion.ManifestJson))
            {
                manifest.RootElement.WriteTo(writer);
            }

            writer.WriteString("title", conversion.Title);
            writer.WriteString("serverUrl", conversion.ServerUrl);
            writer.WriteString("authType", conversion.AuthType);
            writer.WriteStartArray("warnings");
            foreach (var warning in conversion.Warnings)
            {
                writer.WriteStringValue(warning);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var skipped = JsonSerializer.Serialize(conversion.Skipped.Select(s => new { name = s.Name, reason = s.Reason }));
        var proposalText = Encoding.UTF8.GetString(proposal.ToArray());
        return proposalText.Length > 2 * 1024 * 1024 ? new Outcome(ImportUrlRule.TooLargeCode, null, null, data.Length) : new Outcome("OK", proposalText, skipped, data.Length);
    }

    /// <summary>Maps the outbound policy's refusal onto a generic code by its structured reason, never by message text.</summary>
    private static string Map(UnauthorizedTargetException ex) => ex.Reason switch
    {
        TargetRejectionReason.DnsFailed => "DNS_FAILED",
        TargetRejectionReason.PrivateAddress => "PRIVATE_ADDRESS",
        _ => "HOST_NOT_ALLOWED",
    };

    /// <summary>Writes the result of one job and clears its source URL.</summary>
    private async Task WriteAsync(Guid jobId, Outcome outcome, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"UPDATE connectors.SpecImportJobs
SET Status = @S, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @C, ProposalJson = @P, SkippedJson = @K, SourceUrl = NULL
WHERE JobId = @I AND Status = N'Running';";
        command.Parameters.AddWithValue("@S", outcome.ProposalJson is null ? "Failed" : "Completed");
        command.Parameters.AddWithValue("@C", outcome.Code);
        command.Parameters.AddWithValue("@P", (object?)outcome.ProposalJson ?? DBNull.Value);
        command.Parameters.AddWithValue("@K", (object?)outcome.SkippedJson ?? DBNull.Value);
        command.Parameters.AddWithValue("@I", jobId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Runs <see cref="SpecImportWorker"/> on a short poll in the Runner host.</summary>
public sealed class SpecImportHostedService : BackgroundService
{
    private readonly SpecImportWorker _worker;
    private readonly IConfiguration _configuration;
    private readonly ILogger<SpecImportHostedService> _logger;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="worker">The worker.</param>
    /// <param name="configuration">Host configuration (BackgroundServices:Enabled, SpecImport:WorkerEnabled, SpecImport:PollSeconds).</param>
    /// <param name="logger">Logger.</param>
    public SpecImportHostedService(SpecImportWorker worker, IConfiguration configuration, ILogger<SpecImportHostedService> logger)
    {
        _worker = worker;
        _configuration = configuration;
        _logger = logger;
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_configuration.AreBackgroundServicesEnabled() || !_configuration.GetValue("SpecImport:WorkerEnabled", true))
        {
            return;
        }

        var poll = TimeSpan.FromSeconds(Math.Max(1, _configuration.GetValue("SpecImport:PollSeconds", 2)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _worker.RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("The spec import worker pass failed ({FailureType}); it will retry.", ex.GetType().Name);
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
