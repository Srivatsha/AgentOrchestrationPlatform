// File: ArtifactRefResolver.cs
// Resolves the artifactRef input binding {"artifactRef":"<id>"} for the one node type that accepts it today, agent.invoke (build-connector-framework
// D9; controls C42, C44). It runs ONLY inside the consuming node's activity, never in orchestration code, and the agent receives the D7 SUMMARY
// (columns, rowCount, truncated, a sample of at most 50 records and 64 KiB, the artifact id), never the full content: the model must not see full
// large results. Only the id travels through orchestration input and DTF history; the content never does.
// The artifact must belong to the current run: the run's tenant, the run's own project and the run itself, Committed and not expired; every other
// case returns the same null (the caller reports one fixed message), so a guessed or foreign id learns nothing.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Turns an artifactRef into the summary text an agent node receives.</summary>
public static class ArtifactRefResolver
{
    /// <summary>Reads the artifact id out of an artifactRef binding value.</summary>
    /// <param name="value">The property value after binding resolution.</param>
    /// <param name="artifactId">The id.</param>
    /// <returns>True when the value is {"artifactRef":"&lt;guid&gt;"}.</returns>
    public static bool TryReadId(string value, out Guid artifactId)
    {
        artifactId = Guid.Empty;
        try
        {
            using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("artifactRef", out var reference)
                && reference.ValueKind == JsonValueKind.String
                && Guid.TryParse(StripScheme(reference.GetString()!), out artifactId)
                && artifactId != Guid.Empty;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Resolves the reference to the summary JSON, or null when the artifact is not reachable from this run.</summary>
    /// <param name="reader">Reads and decrypts artifacts.</param>
    /// <param name="attribution">The run's own project.</param>
    /// <param name="tenantId">The run's tenant (validated run context).</param>
    /// <param name="runId">The current run.</param>
    /// <param name="artifactId">The referenced artifact.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The summary text, or null.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the artifact in the run's tenant, readable (Committed, not expired); require the same run and the run's own project.
    /// 2. Decrypt and verify; any failure is null.
    /// 3. Build {columns, rowCount, truncated, sample, artifactId} with at most 50 sample records and 64 KiB, and nothing else of the records.
    /// </remarks>
    public static async Task<string?> ResolveSummaryAsync(IArtifactContentReader reader, IRunAttributionReader attribution, Guid tenantId, Guid runId, Guid artifactId, CancellationToken cancellationToken)
    {
        var metadata = await reader.FindReadableAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false);
        var run = await attribution.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false);
        // EI-R10: an intake message's artifact is never "this run's" artifact, checked explicitly rather than through its Guid.Empty RunId.
        if (metadata is null || metadata.IntakeMessageId is not null || metadata.TenantId != tenantId || metadata.RunId != runId || metadata.ProjectId != run.ProjectId
            || !string.Equals(metadata.ContentType, ArtifactContentTypes.Json, StringComparison.Ordinal)) // a screenshot, trace or file is never summarised for the model (BE-C35)
        {
            return null;
        }

        byte[] plaintext;
        try
        {
            plaintext = await reader.ReadPlaintextAsync(metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (ArtifactException)
        {
            return null;
        }

        using var document = JsonDocument.Parse(plaintext, new JsonDocumentOptions { MaxDepth = 64 });
        var records = document.RootElement.GetProperty("records");
        var sample = new List<string>();
        var bytes = 0;
        foreach (var record in records.EnumerateArray().Take(50))
        {
            var text = record.GetRawText();
            var size = Encoding.UTF8.GetByteCount(text) + 1;
            if (bytes + size > 64 * 1024)
            {
                break;
            }

            sample.Add(text);
            bytes += size;
        }

        var truncated = document.RootElement.TryGetProperty("truncated", out var flag) && flag.ValueKind == JsonValueKind.True;
        return "{\"columns\":" + document.RootElement.GetProperty("columns").GetRawText() + ",\"rowCount\":" + records.GetArrayLength()
            + ",\"truncated\":" + (truncated ? "true" : "false") + ",\"sample\":[" + string.Join(',', sample) + "],\"artifactId\":\"" + artifactId.ToString("D") + "\"}";
    }

    /// <summary>Removes the optional <c>artifact://</c> prefix an agent's result may write an artifact reference with (agent contracts), so a reference taken from
    /// <c>{{nodes.x.output.artifacts[0].ref}}</c> works in an artifactRef binding as written.</summary>
    /// <param name="reference">The reference text.</param>
    /// <returns>The text without the prefix.</returns>
    private static string StripScheme(string reference) =>
        reference.StartsWith("artifact://", StringComparison.Ordinal) ? reference["artifact://".Length..] : reference;

    /// <summary>Whether an artifact is one of this run's own (agent contracts: a result's artifact reference must name a real, reachable artifact, not a guessed or foreign id).</summary>
    /// <param name="reader">Reads artifact metadata.</param>
    /// <param name="attribution">The run's own project.</param>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The current run.</param>
    /// <param name="artifactId">The referenced artifact.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True only when the artifact is readable (Committed, not expired) and belongs to this tenant, this run and the run's project. Metadata only: the content is never read.</returns>
    public static async Task<bool> IsRunArtifactAsync(IArtifactContentReader reader, IRunAttributionReader attribution, Guid tenantId, Guid runId, Guid artifactId, CancellationToken cancellationToken)
    {
        var metadata = await reader.FindReadableAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false);
        if (metadata is null || metadata.IntakeMessageId is not null)
        {
            return false; // EI-R10: an intake message's artifact is owned by the message, never by a run.
        }

        var run = await attribution.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false);
        return metadata.TenantId == tenantId && metadata.RunId == runId && metadata.ProjectId == run.ProjectId;
    }
}
