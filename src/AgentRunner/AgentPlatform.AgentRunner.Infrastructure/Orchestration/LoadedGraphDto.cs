// File: LoadedGraphDto.cs
// The flat, DTF-activity-friendly wrapper LoadGraphActivity actually returns: the graph document
// DTO (GraphDocumentMapper's own wire shape) plus the TenantId IWorkflowGraphSource resolved
// alongside it. Kept as its own Infrastructure-local record (not folded into GraphDocumentDto
// itself) because TenantId is not part of the graph's own structure - it is orchestration-scoped
// metadata this component resolves once, at load time, and threads through every subsequent
// NodeContext (see WorkflowOrchestration.cs's own remarks) - see GraphLookupResult.cs's header for
// why the Gateway's fixed wire contract cannot simply carry TenantId through WorkflowRunInput instead.
namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using AgentPlatform.AgentRunner.Application.Dtos;

/// <summary>The wire-shaped result <c>LoadGraphActivity</c> returns, replayed verbatim by DTF on restart.</summary>
/// <param name="TenantId">The tenant that owns the loaded workflow version.</param>
/// <param name="Graph">The flat graph document DTO.</param>
/// <param name="WorkflowId">The owning workflow definition id (null only for graph sources that cannot supply it), used to reject a workflow calling itself.</param>
public sealed record LoadedGraphDto(Guid TenantId, GraphDocumentDto Graph, Guid? WorkflowId = null);
