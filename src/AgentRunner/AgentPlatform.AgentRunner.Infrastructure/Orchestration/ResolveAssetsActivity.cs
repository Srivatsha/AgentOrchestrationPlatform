// File: ResolveAssetsActivity.cs
// The DTF activity that looks up the assets a graph binds. It MUST be an activity: reading
// assets.Assets is real I/O, and recording the result in orchestration history is what makes
// the values replay-stable (an asset edited mid-run does not change what a replayed orchestration
// sees). It is scheduled at most once per run, and only when the graph actually contains an
// {{assets.*}} binding - graphs without one issue exactly the DTF commands they always did.
//
// Consequence worth knowing: values are a SNAPSHOT taken when the run starts, not re-read per node.
// Audit (build-platform-audit PA-F04): a secret asset is recorded as runner.asset.secret-bound by the lookup before its value is returned (required).
// The binding is run-scoped (one snapshot before any node runs), so the record carries the run and the asset, not a node.

using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Input to <see cref="ResolveAssetsActivity"/>.</summary>
/// <param name="TenantId">The workflow's tenant.</param>
/// <param name="WorkflowId">The running workflow (its project is the override scope), or null.</param>
/// <param name="Names">Distinct asset names the graph references.</param>
public sealed record ResolveAssetsRequest(Guid TenantId, Guid? WorkflowId, List<string> Names);

/// <summary>The looked-up assets, by name. Contains no credential material by construction.</summary>
/// <param name="Assets">Name to lookup result.</param>
public sealed record ResolveAssetsResult(Dictionary<string, AssetBindingValue> Assets);

/// <summary>Activity wrapper around <see cref="IAssetValueSource"/>.</summary>
public sealed class ResolveAssetsActivity : AsyncTaskActivity<ResolveAssetsRequest, ResolveAssetsResult>
{
    private readonly IAssetValueSource _source;
    private readonly ILogger<ResolveAssetsActivity> _logger;

    /// <summary>Creates the activity.</summary>
    /// <param name="source">The asset lookup port.</param>
    /// <param name="logger">Structured logger.</param>
    public ResolveAssetsActivity(IAssetValueSource source, ILogger<ResolveAssetsActivity> logger)
    {
        _source = source;
        _logger = logger;
    }

    /// <summary>Looks the names up.</summary>
    /// <param name="context">The DTF task context.</param>
    /// <param name="request">Tenant, workflow and names.</param>
    /// <remarks>
    /// Steps:
    /// 1. Derive the run id from the orchestration instance id (a top-level run's instance id IS its run id; a sub-workflow's is "&lt;run&gt;:w1...", whose
    ///    prefix is the top-level run). No orchestration input changed, so replay is unaffected.
    /// 2. Resolve through the run-aware lookup, which audits every secret binding before returning (build-platform-audit PA-F04); its failure fails the
    ///    activity, and the run ends without the value.
    /// </remarks>
    protected override async Task<ResolveAssetsResult> ExecuteAsync(TaskContext context, ResolveAssetsRequest request)
    {
        _logger.LogInformation("Resolving {Count} asset binding(s) for workflow {WorkflowId}.", request.Names.Count, request.WorkflowId);
        var found = await _source.ResolveForRunAsync(request.TenantId, request.WorkflowId, RunIdOf(context.OrchestrationInstance?.InstanceId), request.Names, CancellationToken.None).ConfigureAwait(false);
        return new ResolveAssetsResult(new Dictionary<string, AssetBindingValue>(found, StringComparer.Ordinal));
    }

    /// <summary>The top-level run id of an orchestration instance id ("&lt;run&gt;" or "&lt;run&gt;:w1..."), or null when it is not a GUID.</summary>
    /// <param name="instanceId">The DTF instance id.</param>
    /// <returns>The run id, or null.</returns>
    internal static Guid? RunIdOf(string? instanceId)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return null;
        }

        var separator = instanceId.IndexOf(':', StringComparison.Ordinal);
        var head = separator < 0 ? instanceId : instanceId[..separator];
        return Guid.TryParse(head, out var runId) ? runId : null;
    }
}
