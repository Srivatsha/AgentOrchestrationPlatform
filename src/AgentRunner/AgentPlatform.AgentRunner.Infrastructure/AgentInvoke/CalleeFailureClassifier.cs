// File: CalleeFailureClassifier.cs
// build-agents-as-tools (queue step 17.1b-1, revision 2: clear refusal reasons). Turns what really happened inside a delegated callee (its Harness outcome, its tool-call records and the shared allowance) into ONE stable
// code, so the caller's model, execution.RunAgentCalls.RefusalCode, the agent.delegated audit and the run page all say the true cause instead of the generic AGENT_REPORTED_FAILED.
// The login cause is read from the typed ErrorCode the tool bindings put on each tool call (ToolInvocationResult.ErrorCode, copied onto HarnessToolCallRecord by the Harness); no message or JSON text is parsed.
// Codes are plain upper-case words that fit the RunAgentCalls CHECK (A-Z, 0-9, underscore; NVARCHAR(50)); no migration is needed. Nothing here holds a prompt, input, output, secret, scope name or connection detail.

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Stable codes for why a delegated callee did not give an answer, and the mapping from its Harness result.</summary>
public static class CalleeFailureClassifier
{
    /// <summary>The callee could not sign in to its data source (a credential or login checkout was refused).</summary>
    public const string LoginRefusedCode = "CALLEE_LOGIN_REFUSED";

    /// <summary>The callee used all its model turns without finishing.</summary>
    public const string IterationLimitCode = "CALLEE_ITERATION_LIMIT";

    /// <summary>The callee's result did not fit its output contract, even after the one repair.</summary>
    public const string OutputMismatchCode = "AGENT_OUTPUT_MISMATCH";

    /// <summary>The generic fallback: the callee reported it failed, or gave no usable answer.</summary>
    public const string ReportedFailedCode = "AGENT_REPORTED_FAILED";

    /// <summary>Tool error codes (set by the bindings) that mean a login or credential checkout was refused.</summary>
    private static readonly HashSet<string> LoginCodes = new(StringComparer.Ordinal)
    {
        "LOGIN_REFUSED", "LOGIN_NOT_IN_VAULT", "LOGIN_NOT_CONFIGURED", "LOGIN_SOURCE_UNAVAILABLE", "LINK_LOGIN_INVALID", "credential_unavailable",
    };

    /// <summary>Tells whether a tool error code means a login or credential checkout was refused.</summary>
    /// <param name="code">The tool call's typed error code, or null.</param>
    /// <returns>True for a login or credential refusal code.</returns>
    public static bool IsLoginCode(string? code) => code is not null && LoginCodes.Contains(code);

    /// <summary>Works out the code of a callee that gave no valid answer.</summary>
    /// <param name="result">The callee's Harness result.</param>
    /// <param name="allowance">The step's shared allowance (an exhausted counter explains a stopped loop).</param>
    /// <returns>The specific code, or <see cref="ReportedFailedCode"/> when nothing more specific is known.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A model or budget failure of the Harness itself (LLM budget, context, model call) keeps its own code: the login cause is not the reason there.
    /// 2. Otherwise, if any of the callee's tool calls failed with a login or credential refusal, the code is CALLEE_LOGIN_REFUSED (the real cause, whatever the model then did).
    /// 3. Otherwise by outcome: an invalid submission is AGENT_OUTPUT_MISMATCH; the turn limit is BUDGET_EXHAUSTED when the shared allowance is spent, else CALLEE_ITERATION_LIMIT;
    ///    a platform fault is TOOL_PLATFORM_FAULT; a submission that says failed, and anything else, is the fallback AGENT_REPORTED_FAILED (no result at all stays NO_RESULT).
    /// </remarks>
    public static string Classify(HarnessResult result, AgentPlatform.AgentHarness.Application.Models.StepAllowance allowance)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(allowance);
        switch (result.Outcome)
        {
            case HarnessOutcome.LlmBudgetExceeded:
                return "LLM_BUDGET_EXCEEDED";
            case HarnessOutcome.ContextLimitExceeded:
                return "CONTEXT_LIMIT";
            case HarnessOutcome.LlmCallFailed:
                return "MODEL_CALL_FAILED";
        }

        if (result.ToolCalls is { Count: > 0 } && result.ToolCalls.Any(c => !c.Succeeded && IsLoginCode(c.ErrorCode)))
        {
            return LoginRefusedCode;
        }

        return result.Outcome switch
        {
            HarnessOutcome.ResultInvalid => OutputMismatchCode,
            HarnessOutcome.MaxIterationsExceeded => allowance.RemainingTurns < 1 || allowance.RemainingToolCalls < 1 ? DelegatedCallRunner.BudgetExhaustedCode : IterationLimitCode,
            HarnessOutcome.ToolPlatformFault => "TOOL_PLATFORM_FAULT",
            HarnessOutcome.ResultSubmitted => ReportedFailedCode,
            _ => "NO_RESULT",
        };
    }
}
