// File: ResolveSubWorkflowActivity.cs
// The DTF activity that resolves a workflow.call node's target workflow to the version id that is
// promoted RIGHT NOW. It must be an activity: the lookup is real I/O, and recording its result in
// orchestration history is exactly what makes the choice replay-stable - if the target were
// re-resolved on replay, a promotion that landed mid-run could make the replayed orchestration
// schedule a different sub-orchestration than the original did and corrupt the history.

using AgentPlatform.AgentRunner.Application.Interfaces;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Input to <see cref="ResolveSubWorkflowActivity"/>.</summary>
/// <param name="TenantId">The calling run's tenant; the lookup is scoped to it.</param>
/// <param name="CallerWorkflowId">The calling workflow, whose project the target must share.</param>
/// <param name="TargetWorkflowId">The workflow definition to resolve.</param>
public sealed record ResolveSubWorkflowRequest(Guid TenantId, Guid CallerWorkflowId, Guid TargetWorkflowId);

/// <summary>Activity wrapper around <see cref="ISubWorkflowVersionResolver"/>; returns the promoted version id, or <c>null</c> when none.</summary>
public sealed class ResolveSubWorkflowActivity : AsyncTaskActivity<ResolveSubWorkflowRequest, Guid?>
{
    private readonly ISubWorkflowVersionResolver _resolver;
    private readonly ILogger<ResolveSubWorkflowActivity> _logger;

    /// <summary>Creates the activity over the resolver port.</summary>
    /// <param name="resolver">The Registry-backed resolver.</param>
    /// <param name="logger">Structured logger.</param>
    public ResolveSubWorkflowActivity(ISubWorkflowVersionResolver resolver, ILogger<ResolveSubWorkflowActivity> logger)
    {
        _resolver = resolver;
        _logger = logger;
    }

    /// <summary>Resolves the target's promoted version for the request's tenant.</summary>
    /// <param name="context">The DTF task context.</param>
    /// <param name="request">Tenant and target workflow.</param>
    protected override async Task<Guid?> ExecuteAsync(TaskContext context, ResolveSubWorkflowRequest request)
    {
        _logger.LogInformation("Resolving promoted version of sub-workflow {WorkflowId}.", request.TargetWorkflowId);
        return await _resolver.ResolvePromotedVersionAsync(request.TenantId, request.CallerWorkflowId, request.TargetWorkflowId, CancellationToken.None).ConfigureAwait(false);
    }
}
