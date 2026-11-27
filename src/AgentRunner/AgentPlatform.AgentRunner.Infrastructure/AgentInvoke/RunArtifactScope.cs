// File: RunArtifactScope.cs
// The ONE rule that decides whether a run may read an artifact as file content (build-pdf-document-reading, moved here by build-tabular-file-reading TF-C01). Both ReadDocumentRuntime
// (read_document) and ReadTableNodeExecutor (file.read_table) call it, so there is no second scoping rule.
//
// THE RULE: the artifact must be in the run's tenant (taken from the validated run context, never from arguments), Committed and not expired (IArtifactContentReader.FindReadableAsync),
// belong to the run's own project (read from the run's own records through IRunAttributionReader) and either to THIS run (IntakeMessageId is null AND RunId equals the run; EI-R10: never
// through the Guid.Empty RunId of an intake artifact) or be an email attachment the run may read (IIntakeArtifactReadPolicy.MayReadAsync: the run started for its message or holding its
// grant). A zip, png or jpeg artifact (a Playwright trace or a screenshot or an image attachment) is never file content: the same answer as a missing one, decided before any byte is read.
// Every unreachable case is the IDENTICAL "not found" result, so a guessed or foreign id learns nothing. An unknown run (InvalidOperationException) is not found; no composed intake policy
// means intake artifacts are unreachable. A failure of the store or the database (a SqlException, a timeout, anything else) is NOT turned into "found" or "not found": it propagates, and
// the caller decides (file.read_table maps it to FILE_UNAVAILABLE; read_document keeps its earlier behaviour of letting it propagate).
// Logs: none here (the callers log ids and codes only).

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.EmailIntake.Application;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>The answer of the scoping rule.</summary>
/// <param name="Metadata">The artifact row when the run may read it as file content, otherwise null (the one not-found answer).</param>
/// <param name="RunProjectId">The run's own project when it could be read (null for an unknown run or a project-less run). Used for audit records, never to decide access.</param>
public sealed record RunArtifactScopeResult(ArtifactMetadata? Metadata, Guid? RunProjectId)
{
    /// <summary>True when the run may read the artifact.</summary>
    public bool IsReachable => Metadata is not null;
}

/// <summary>Decides whether a run may read an artifact as file content. See the file header for the rule.</summary>
public sealed class RunArtifactScope
{
    private readonly IArtifactContentReader _reader;
    private readonly IRunAttributionReader _attribution;
    private readonly IIntakeArtifactReadPolicy? _intakeAccess;

    /// <summary>Creates the helper.</summary>
    /// <param name="reader">Finds the readable artifact row.</param>
    /// <param name="attribution">The run's own project, from its records.</param>
    /// <param name="intakeAccess">The intake grant policy (null: email attachments are unreachable).</param>
    public RunArtifactScope(IArtifactContentReader reader, IRunAttributionReader attribution, IIntakeArtifactReadPolicy? intakeAccess = null)
    {
        _reader = reader;
        _attribution = attribution;
        _intakeAccess = intakeAccess;
    }

    /// <summary>Applies the scoping rule to one artifact id.</summary>
    /// <param name="tenantId">The run's tenant (from the validated run context).</param>
    /// <param name="runId">The run.</param>
    /// <param name="artifactId">The requested artifact id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The row when reachable, otherwise a result with no row (one identical answer).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the artifact in the run's tenant, readable (Committed, not expired), then read the run's own attribution.
    /// 2. Reachable when the artifact is this run's own (no intake message owns it and RunId matches) or an intake attachment the intake policy allows for this run.
    /// 3. Not reachable when the row is missing, is of another tenant, is not reachable per step 2, or is in a project other than the run's.
    /// 4. An InvalidOperationException (the run is unknown for the tenant) is the same not-found answer; any other exception propagates to the caller.
    /// 5. A zip, png or jpeg artifact is the same not-found answer, before any byte is read.
    /// </remarks>
    public async Task<RunArtifactScopeResult> ResolveAsync(Guid tenantId, Guid runId, Guid artifactId, CancellationToken cancellationToken)
    {
        ArtifactMetadata? metadata;
        Guid? runProjectId = null;
        try
        {
            metadata = await _reader.FindReadableAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false);
            var attribution = await _attribution.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false);
            runProjectId = attribution.ProjectId;
            // build-email-intake Q1: an email attachment (owned by an intake message) is readable by the run started for that message or holding its grant.
            // EI-R10: the run's own artifact is matched only when no intake message owns it (never through the Guid.Empty RunId of an intake artifact).
            var reachable = metadata is not null && ((metadata.IntakeMessageId is null && metadata.RunId == runId)
                || (metadata.IntakeMessageId is { } messageId && _intakeAccess is not null && await _intakeAccess.MayReadAsync(tenantId, runId, messageId, cancellationToken).ConfigureAwait(false)));
            if (metadata is null || metadata.TenantId != tenantId || !reachable || metadata.ProjectId != attribution.ProjectId)
            {
                metadata = null;
            }
        }
        catch (InvalidOperationException)
        {
            // An unknown run for this tenant: the same answer as every other not-found case.
            metadata = null;
        }

        if (metadata is not null && metadata.ContentType is ArtifactContentTypes.Zip or ArtifactContentTypes.Png or ArtifactContentTypes.Jpeg)
        {
            // A browser trace (credential-bearing, Admin download only) or a screenshot is never file content: the same answer as a missing one, and its bytes are never read (octet-stream stays readable).
            metadata = null;
        }

        return new RunArtifactScopeResult(metadata, runProjectId);
    }
}
