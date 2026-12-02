// File: RunnerArtifactSink.cs
// The Runner's implementation of the Toolkit's artifact sink port (build-connector-framework D7, D8; controls C37, C41). It stores a large result as
// an encrypted artifact through IArtifactWriter. Where the artifact belongs comes ONLY from the run's own records: the tenant is the validated run
// context's, the project is read from execution.RunHistory through registry.WorkflowVersions and registry.WorkflowDefinitions (IRunAttributionReader),
// the run is the run, and the step segment is the Guid form of the node id (NodeKey.FromNodeId). Nothing in a tool's arguments, the model's output or
// the response can change any of them. A quota or backend failure is returned as a code, never thrown.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary>Writes result artifacts for the definition path.</summary>
public sealed class RunnerArtifactSink : IResultArtifactSink, IBinaryArtifactSink
{
    private readonly IArtifactWriter _writer;
    private readonly IRunAttributionReader _attribution;

    /// <summary>Creates the sink.</summary>
    /// <param name="writer">The artifact writer (the disabled one when no backend is configured).</param>
    /// <param name="attribution">Reads the run's project from its own records.</param>
    public RunnerArtifactSink(IArtifactWriter writer, IRunAttributionReader attribution)
    {
        _writer = writer;
        _attribution = attribution;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the run's project from its own records (tenant from the validated run context).
    /// 2. Turn the node id into its Guid key and hand the document to the writer with the tool version that produced it (Guid.Empty, a capability action of build-capabilities-17b, is stored as no tool version).
    /// 3. Return the artifact id or the writer's code.
    /// </remarks>
    public async Task<ArtifactSinkResult> WriteAsync(ArtifactSinkScope scope, byte[] document, int recordCount, CancellationToken cancellationToken)
    {
        var attribution = await _attribution.GetAsync(scope.TenantId, scope.RunId, cancellationToken).ConfigureAwait(false);
        var result = await _writer.WriteAsync(
            new ArtifactWriteRequest(scope.TenantId, attribution.ProjectId, scope.RunId, NodeKey.FromNodeId(scope.NodeId), scope.ToolVersionId == Guid.Empty ? null : scope.ToolVersionId, recordCount, document),
            cancellationToken).ConfigureAwait(false);
        return new ArtifactSinkResult(result.ArtifactId, result.UnavailableCode);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the run's project from its own records (tenant from the validated run context).
    /// 2. Hand the bytes and the content type to the writer, which checks the type list, the signature and the quotas, and encrypts like any artifact.
    /// 3. Return the artifact id or the writer's code.
    /// </remarks>
    public async Task<ArtifactSinkResult> WriteBinaryAsync(ArtifactSinkScope scope, string contentType, byte[] content, CancellationToken cancellationToken)
    {
        var attribution = await _attribution.GetAsync(scope.TenantId, scope.RunId, cancellationToken).ConfigureAwait(false);
        var result = await _writer.WriteAsync(
            new ArtifactWriteRequest(scope.TenantId, attribution.ProjectId, scope.RunId, NodeKey.FromNodeId(scope.NodeId), scope.ToolVersionId == Guid.Empty ? null : scope.ToolVersionId, 0, content, contentType),
            cancellationToken).ConfigureAwait(false);
        return new ArtifactSinkResult(result.ArtifactId, result.UnavailableCode);
    }
}
