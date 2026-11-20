// File: ReadArtifactTool.cs
// The built-in read_artifact agent tool (build-connector-framework D9; controls C42, C43). A definition-backed tool whose result was large returns a
// summary and an artifact id; the model may page through the stored records with this tool, but never see the whole result:
//   * Arguments are exactly { artifactId, offset >= 0, limit 1..50 } (anything else is refused).
//   * The artifact must belong to the CURRENT run: same tenant (the run's), same project and same run, be Committed and not expired. Every other
//     case (foreign tenant, other run of the same project, other project, expired, Pending, deleted, random id) returns the IDENTICAL result bytes.
//   * One page is at most 50 records and 64 KiB. One agent.invoke node visit may read at most 200 records and 256 KiB in total (one instance of this
//     class lives for one node visit); past that every call returns ARTIFACT_READ_BUDGET_EXHAUSTED.
//   * Each call is an ordinary tool call, so the Harness counts it against the per-response and per-node tool-call caps.
// The tenant is the run's (validated run context), the project comes from the run's own records, never from the arguments.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>The outcome of one read_artifact call.</summary>
/// <param name="Json">The JSON handed to the model.</param>
/// <param name="Succeeded">True when a page was returned.</param>
public sealed record ReadArtifactOutcome(string Json, bool Succeeded);

/// <summary>Pages through a run's artifact within a per-node-visit budget.</summary>
public sealed class ReadArtifactTool
{
    /// <summary>The tool's name as the model sees it (reserved: no tenant tool may use it).</summary>
    public const string ToolName = "read_artifact";

    /// <summary>The tool description offered to the model.</summary>
    public const string Description = "Reads a page of records from a stored result. Use the artifactId from a tool result that said the result was too large to return in full. Returns at most 50 records per call.";

    /// <summary>The input schema offered to the model.</summary>
    public const string InputSchemaJson = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"artifactId\"],\"properties\":{\"artifactId\":{\"type\":\"string\",\"description\":\"The artifact id from the tool result.\"},\"offset\":{\"type\":\"integer\",\"minimum\":0,\"description\":\"Index of the first record, default 0.\"},\"limit\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":50,\"description\":\"Records to return, default 50.\"}}}";

    /// <summary>Records one page may return at most.</summary>
    public const int PageRecords = 50;

    /// <summary>Bytes one page may return at most (64 KiB).</summary>
    public const int PageBytes = 64 * 1024;

    /// <summary>Records one node visit may read in total.</summary>
    public const int BudgetRecords = 200;

    /// <summary>Bytes one node visit may read in total (256 KiB).</summary>
    public const int BudgetBytes = 256 * 1024;

    private const string NotFoundJson = "{\"error\":\"artifact_not_found\",\"message\":\"No such artifact.\"}";

    private readonly IArtifactContentReader _reader;
    private readonly IRunAttributionReader _attribution;
    private readonly ILogger _logger;
    private readonly int _budgetRecords;
    private readonly int _budgetBytes;
    private int _usedRecords;
    private int _usedBytes;

    /// <summary>Creates the tool for one node visit.</summary>
    /// <param name="reader">Reads and decrypts artifacts.</param>
    /// <param name="attribution">The run's own project (from its records).</param>
    /// <param name="logger">Logger (ids and counts only).</param>
    /// <param name="budgetRecords">The record budget; lower than 200 only (tests and tenants may lower it, never raise it).</param>
    /// <param name="budgetBytes">The byte budget; lower than 256 KiB only.</param>
    public ReadArtifactTool(IArtifactContentReader reader, IRunAttributionReader attribution, ILogger logger, int budgetRecords = BudgetRecords, int budgetBytes = BudgetBytes)
    {
        _reader = reader;
        _attribution = attribution;
        _logger = logger;
        _budgetRecords = Math.Min(budgetRecords, BudgetRecords);
        _budgetBytes = Math.Min(budgetBytes, BudgetBytes);
    }

    /// <summary>Reads one page.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The current run.</param>
    /// <param name="argumentsJson">The model's arguments.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The page, or a coded refusal.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the arguments strictly (artifactId, optional offset and limit); anything else is invalid_arguments.
    /// 2. Refuse with ARTIFACT_READ_BUDGET_EXHAUSTED when this node visit has spent its records or bytes.
    /// 3. Find the artifact in the run's tenant, readable (Committed, not expired); require the same run and the run's own project; every failure is
    ///    the identical artifact_not_found.
    /// 4. Decrypt, verify, and take records from the offset up to the smaller of the limit, the page limits and what is left of the budget.
    /// 5. Spend the budget and return {artifactId, offset, returned, totalRecords, hasMore, records}.
    /// </remarks>
    public async Task<ReadArtifactOutcome> ReadAsync(Guid tenantId, Guid runId, string argumentsJson, CancellationToken cancellationToken)
    {
        if (!TryParse(argumentsJson, out var artifactId, out var offset, out var limit))
        {
            return new ReadArtifactOutcome("{\"error\":\"invalid_arguments\",\"message\":\"Provide artifactId, and optionally offset (0 or more) and limit (1 to 50).\"}", false);
        }

        if (_usedRecords >= _budgetRecords || _usedBytes >= _budgetBytes)
        {
            return new ReadArtifactOutcome("{\"error\":\"" + ArtifactErrorCodes.ReadBudgetExhausted + "\",\"message\":\"The read budget for this step is used up; answer from what you have.\"}", false);
        }

        var metadata = await _reader.FindReadableAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false);
        var attribution = await _attribution.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false);
        // EI-R10: an intake message's artifact is never this run's, checked explicitly rather than through its Guid.Empty RunId (read_document is its reader).
        if (metadata is null || metadata.IntakeMessageId is not null || metadata.RunId != runId || metadata.ProjectId != attribution.ProjectId || metadata.TenantId != tenantId)
        {
            return new ReadArtifactOutcome(NotFoundJson, false);
        }

        // BE-C35: only a result document is readable by the model; screenshots, traces and files (non-JSON content types) are refused before a byte is decrypted.
        if (!string.Equals(metadata.ContentType, ArtifactContentTypes.Json, StringComparison.Ordinal))
        {
            return new ReadArtifactOutcome("{\"error\":\"artifact_not_readable\",\"message\":\"This artifact is not a result document and cannot be read here.\"}", false);
        }

        byte[] plaintext;
        try
        {
            plaintext = await _reader.ReadPlaintextAsync(metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (ArtifactException ex)
        {
            _logger.LogWarning("read_artifact: artifact {ArtifactId} could not be read: {Code}.", artifactId, ex.Code);
            return new ReadArtifactOutcome(ex.Code == ArtifactErrorCodes.NotFound ? NotFoundJson : "{\"error\":\"artifact_unavailable\",\"message\":\"The artifact cannot be read right now.\"}", false);
        }

        using var document = JsonDocument.Parse(plaintext, new JsonDocumentOptions { MaxDepth = 64 });
        var all = document.RootElement.GetProperty("records");
        var total = all.GetArrayLength();
        var allowedRecords = Math.Min(Math.Min(limit, PageRecords), _budgetRecords - _usedRecords);
        var allowedBytes = Math.Min(PageBytes, _budgetBytes - _usedBytes);
        var texts = new List<string>();
        var bytes = 0;
        for (var i = offset; i < total && texts.Count < allowedRecords; i++)
        {
            var text = all[i].GetRawText();
            var size = Encoding.UTF8.GetByteCount(text) + 1;
            if (bytes + size > allowedBytes)
            {
                break;
            }

            texts.Add(text);
            bytes += size;
        }

        _usedRecords += texts.Count;
        _usedBytes += bytes;
        var hasMore = offset + texts.Count < total;
        _logger.LogInformation("read_artifact: artifact {ArtifactId} offset {Offset} returned {Returned} record(s).", artifactId, offset, texts.Count);
        return new ReadArtifactOutcome(
            "{\"artifactId\":\"" + artifactId.ToString("D") + "\",\"offset\":" + offset + ",\"returned\":" + texts.Count + ",\"totalRecords\":" + total
            + ",\"hasMore\":" + (hasMore ? "true" : "false") + ",\"records\":[" + string.Join(',', texts) + "]}", true);
    }

    /// <summary>Parses the arguments strictly.</summary>
    private static bool TryParse(string json, out Guid artifactId, out int offset, out int limit)
    {
        artifactId = Guid.Empty;
        offset = 0;
        limit = PageRecords;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var sawId = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "artifactId" when property.Value.ValueKind == JsonValueKind.String && Guid.TryParse(property.Value.GetString(), out artifactId) && artifactId != Guid.Empty:
                        sawId = true;
                        break;
                    case "offset" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out offset) && offset >= 0:
                        break;
                    case "limit" when property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out limit) && limit is >= 1 and <= PageRecords:
                        break;
                    default:
                        return false;
                }
            }

            return sawId;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
