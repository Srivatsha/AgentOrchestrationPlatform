// File: IntakeArtifactWriter.cs
// Stores one accepted email attachment in the artifact store (control EI-C27; owner question Q1, architect decision): the artifact is owned by the intake message
// (artifacts.Artifacts.IntakeMessageId, RunId NULL), carries the intake's tenant and project and the canonical sniffed content type, is encrypted like every
// artifact (the envelope's associated data binds the message id), and is keyed tenant/{t}/project/{p}/intake/{messageId}/{artifactId}.bin. The tenant artifact
// quota still applies. The node key is a fixed Guid (no workflow node owns an email attachment).

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.EmailIntake.Application;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>Writes intake attachments through the artifact writer.</summary>
public sealed class IntakeArtifactWriter : IIntakeArtifactWriter
{
    /// <summary>The fixed node key of email attachments.</summary>
    public static readonly Guid EmailAttachmentNodeKey = new("e3a11a7c-0000-4000-8000-00000000e3a1");

    private readonly IArtifactWriter _writer;

    /// <summary>Creates the writer.</summary>
    /// <param name="writer">The artifact writer (Runner only).</param>
    public IntakeArtifactWriter(IArtifactWriter writer) => _writer = writer;

    /// <inheritdoc/>
    public async Task<IntakeArtifactResult> WriteAsync(Guid tenantId, Guid projectId, Guid messageId, string contentType, byte[] content, CancellationToken cancellationToken)
    {
        var result = await _writer.WriteAsync(
            new ArtifactWriteRequest(tenantId, projectId, Guid.Empty, EmailAttachmentNodeKey, null, 0, content, contentType, messageId),
            cancellationToken).ConfigureAwait(false);
        return new IntakeArtifactResult(result.ArtifactId, result.UnavailableCode);
    }
}
