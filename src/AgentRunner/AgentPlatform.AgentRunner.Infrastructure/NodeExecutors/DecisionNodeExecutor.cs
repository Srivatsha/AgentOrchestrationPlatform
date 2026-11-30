// File: DecisionNodeExecutor.cs
// The "decision" node type this component ships - one executor, reused by BOTH of the sample
// workflow's decision nodes ("Data valid?", "Approved?" - platform-flow-atlas.html §02), each
// configured differently via Properties (see DecisionNodeOptions.cs). All real evaluation logic
// lives in the pure Application.Services.DecisionNodeExecutorSupport - this class is only the
// side-effect-free (but still DTF-activity-hosted, per §7's uniform ExecuteAsync contract) glue
// between NodeContext and that support class.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Executor for a config-driven "decision" node - branches purely on the preceding node's structured output.</summary>
public sealed class DecisionNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "decision";

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Evaluates this decision node's configured rule and reports the "yes"/"no" outcome.
    /// </summary>
    /// <param name="context">The decision node's context - its own configuration, plus the preceding node's output.</param>
    /// <param name="cancellationToken">Unused - this executor performs no I/O; evaluation is pure.</param>
    /// <returns>
    /// <see cref="NodeResult"/> with Status Succeeded ("yes"/OnSuccess) when the configured rule
    /// matches; otherwise Status Failed with <c>ErrorCategory</c> left <c>null</c> ("no"/OnFailure
    /// - a normal business branch, never a system error - per NodeOutcome.cs's own documented
    /// convention: "distinguished only by NodeResult's separate ErrorCategory field, which a
    /// decision node's own successful 'no' branch never sets").
    /// </returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse this node's Properties into DecisionNodeOptions.
    /// 2. Delegate to the pure DecisionNodeExecutorSupport.Evaluate.
    /// 3. Map true/false onto Succeeded/Failed, constructing the Failed case directly (not via
    ///    NodeResult.Failed's factory, which requires a category) so ErrorCategory stays null - a
    ///    decision node is idempotent by construction, since it performs no side effect and is a
    ///    pure function of its (already-recorded) input.
    /// </remarks>
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        var options = DecisionNodeOptions.FromProperties(context.Properties);

        bool isYes;
        if (options.CompareWithBinding is null)
        {
            isYes = DecisionNodeExecutorSupport.Evaluate(
                context.PreviousOutputPayloadJson,
                options.Field,
                options.ComparisonOperator,
                options.ExpectedValue);
        }
        else
        {
            // build-calculate-step: compare with another value from the run, by the engine's shared comparison rules (all logic in DecisionTwoValueComparison).
            var compared = DecisionTwoValueComparison.Evaluate(context.PreviousOutputPayloadJson, options.Field, options.ComparisonOperator, options.CompareWithResolvedJson!);
            if (!compared.Ok)
            {
                return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, $"Decision '{context.NodeId}': {compared.Message}"));
            }

            isYes = compared.Matched;
        }

        var outputPayloadJson = System.Text.Json.JsonSerializer.Serialize(new { decisionField = options.Field, matched = isYes });

        var result = isYes
            ? NodeResult.Succeeded(context.NodeId, outputPayloadJson, outputSummary: $"Decision '{context.NodeId}': yes.")
            : new NodeResult(context.NodeId, NodeExecutionStatus.Failed, outputPayloadJson, $"Decision '{context.NodeId}': no.", ErrorCategory: null, ErrorMessage: null, ExternalEventName: null);

        return Task.FromResult(result);
    }
}
