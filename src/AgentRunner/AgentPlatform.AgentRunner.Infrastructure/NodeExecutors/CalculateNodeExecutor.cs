// File: CalculateNodeExecutor.cs
// The "transform.calculate" node type (build-calculate-step, display name "Calculate"): named values computed from expressions over bindings by the shared expression engine
// (src/Expressions; grammar in src/Expressions/GRAMMAR.md). Deterministic and pure: no I/O, no clock, no randomness, no reflection, no code execution.
//
// BINDINGS ARE VALUES: the orchestrator resolved every {{reference}} the expressions use into "ValuesResolved" (typed JSON values keyed by reference, see CalculateBindings) before
// this activity was scheduled. The executor hands them to the engine as values; a value that looks like an expression is plain text and is never parsed or resolved again.
//
// FAILURE: every failure (a syntax error, an unknown name, division by zero, a missing value, a type mismatch, a limit) is a Validation failure, so it is never retried, and it
// takes the step's On error edge like any failed step. The message names the line and the reason only, never a value, and the logger gets the line and reason code only.
//
// BOUNDS: the engine charges every evaluation against a work budget (5,000,000 units, see GRAMMAR.md section 9) and fails with TooMuchWork when it is spent. As a backstop the
// executor also gives the evaluation a wall-clock deadline (5 seconds by default, a linked token the engine checks every 1,024 work units); when it passes the step fails with a
// Validation failure naming the reason TimedOut. A real cancellation of the activity (shutdown) is not a failure: it propagates as OperationCanceledException.
//
// OUTPUT: one object of the named values in line order, so a later binding reads {{nodes.<id>.output.<name>}}. It is capped at MaxOutputBytes (the same cap as Map Data).
// The summary states a count only.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.Expressions.Application;
using AgentPlatform.Expressions.Domain;

/// <summary>Executor for a <c>"transform.calculate"</c> node: named values from expressions.</summary>
public sealed class CalculateNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = CalculateBindings.NodeType;

    /// <summary>Largest output object, in UTF-8 bytes (the step output cap; the same as the Map Data node's).</summary>
    public const int MaxOutputBytes = MappingEvaluator.MaxOutputBytes;

    /// <summary>The default wall-clock deadline of one evaluation.</summary>
    public static readonly TimeSpan DefaultDeadline = TimeSpan.FromSeconds(5);

    private readonly IExpressionCalculator _calculator;

    /// <summary>Creates the executor.</summary>
    /// <param name="calculator">The expression calculator.</param>
    public CalculateNodeExecutor(IExpressionCalculator calculator) => _calculator = calculator;

    /// <summary>The wall-clock deadline of one evaluation (tests shorten it).</summary>
    public TimeSpan Deadline { get; init; } = DefaultDeadline;

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>Calculates the node's named values.</summary>
    /// <param name="context">The node's context; only its Properties are read.</param>
    /// <param name="cancellationToken">Cancellation of the activity; the evaluation honours it (it propagates) and also runs under the wall-clock <see cref="Deadline"/>.</param>
    /// <returns>The object of named values as the output, or a Validation failure.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the options; missing Values or malformed resolved values are a Validation failure.
    /// 2. When the expressions use bindings but the orchestrator gave no resolved copy, refuse (resolved data must come from the orchestrator, never be looked up here).
    /// 3. Evaluate through the calculator under a linked token with the deadline; a TimedOut failure while the activity's own token is cancelled is rethrown as a cancellation,
    ///    otherwise it is a Validation failure; any other failure carries its line and reason code. When the failure is a missing value, add the reason the resolver gave for the first
    ///    unresolved reference on that line (a path or node name, never a value).
    /// 4. Refuse an output above the cap; otherwise return the object with a count-only summary.
    /// </remarks>
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        CalculateNodeOptions options;
        try
        {
            options = CalculateNodeOptions.FromProperties(context.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return Task.FromResult(Fail(context, ex.Message));
        }

        var uses = ExpressionEngine.FindBindings(options.Values);
        if (uses.Count > 0 && !context.Properties.ContainsKey("ValuesResolved"))
        {
            return Task.FromResult(Fail(context, "The step's bindings were not resolved before the node ran."));
        }

        CalculationOutcome outcome;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(Deadline);
            outcome = _calculator.Calculate(options.Values, options.ResolvedValues, deadline.Token);
        }

        if (!outcome.Succeeded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var failure = outcome.Failure!;
            var message = $"Calculate '{context.NodeId}': {failure.Message}";
            if (failure.Code == ReasonCodes.MissingValue)
            {
                var reason = uses.Where(u => u.Line == failure.Line && options.UnresolvedReasons.ContainsKey(u.Reference))
                    .Select(u => options.UnresolvedReasons[u.Reference]).FirstOrDefault();
                if (!string.IsNullOrEmpty(reason))
                {
                    message += " " + reason;
                }
            }

            return Task.FromResult(Fail(context, message));
        }

        var json = outcome.OutputJson!;
        if (Encoding.UTF8.GetByteCount(json) > MaxOutputBytes)
        {
            return Task.FromResult(Fail(context, $"Calculate '{context.NodeId}': the calculated values are larger than {MaxOutputBytes} bytes."));
        }

        return Task.FromResult(NodeResult.Succeeded(context.NodeId, json, $"Calculated {outcome.Values.Count} value(s)."));
    }

    /// <summary>Builds the Validation failure result (never retried).</summary>
    /// <param name="context">The node's context.</param>
    /// <param name="message">The message (a line and a reason, never a value).</param>
    /// <returns>The failed result.</returns>
    private static NodeResult Fail(NodeContext context, string message) => NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, message);
}
