// File: ResolveAssetsActivity.cs
// The DTF activity that looks up the assets a graph binds. It MUST be an activity: reading
// assets.Assets is real I/O, and recording the result in orchestration history is what makes
// the values replay-stable (an asset edited mid-run does not change what a replayed orchestration
// sees). It is scheduled at most once per run, and only when the graph actually contains an
// {{assets.*}} binding - graphs without one issue exactly the DTF commands they always did.
//
// Consequence worth knowing: values are a SNAPSHOT taken when the run starts, not re-read per node.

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
    protected override async Task<ResolveAssetsResult> ExecuteAsync(TaskContext context, ResolveAssetsRequest request)
    {
        _logger.LogInformation("Resolving {Count} asset binding(s) for workflow {WorkflowId}.", request.Names.Count, request.WorkflowId);
        var found = await _source.ResolveAsync(request.TenantId, request.WorkflowId, request.Names, CancellationToken.None).ConfigureAwait(false);
        return new ResolveAssetsResult(new Dictionary<string, AssetBindingValue>(found, StringComparer.Ordinal));
    }
}
