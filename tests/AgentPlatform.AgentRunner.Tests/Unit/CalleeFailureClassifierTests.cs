// File: CalleeFailureClassifierTests.cs
// build-agents-as-tools (queue step 17.1b-1, revision 2: clear refusal reasons). Unit tests, no database and no model, of the mapping from what really happened inside a delegated callee to ONE stable code:
//   * every code of the mapping, including the generic fallback AGENT_REPORTED_FAILED;
//   * the login cause is read from the typed ErrorCode of the callee's tool calls (never from message text) and wins over a stopped loop;
//   * LocalAgentCallTransport.Map turns a valid submission into a completed result and every other outcome into a failed one with the classified code;
//   * the plain message of each code is short and holds no scope, connection, secret or vault word (leak check), and every code fits the RunAgentCalls CHECK (A-Z, 0-9, underscore, at most 50).

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using Xunit;

/// <summary>The cause-to-code mapping of a failed delegated call; see the file header.</summary>
public sealed class CalleeFailureClassifierTests
{
    private static HarnessResult Result(HarnessOutcome outcome, params HarnessToolCallRecord[] calls) =>
        new(outcome, null, null!, 1, calls, null, null, null);

    private static HarnessToolCallRecord Call(bool succeeded, string? code) =>
        new(1, "tc1", "lookup", "{}", succeeded, false, "{}", code);

    private static StepAllowance Left(int turns, int toolCalls) => new(turns, toolCalls);

    /// <summary>Each outcome maps to its own code; the generic fallback is only for a submission that says failed.</summary>
    [Theory]
    [InlineData(HarnessOutcome.ResultInvalid, "AGENT_OUTPUT_MISMATCH")]
    [InlineData(HarnessOutcome.MaxIterationsExceeded, "CALLEE_ITERATION_LIMIT")]
    [InlineData(HarnessOutcome.LlmBudgetExceeded, "LLM_BUDGET_EXCEEDED")]
    [InlineData(HarnessOutcome.ContextLimitExceeded, "CONTEXT_LIMIT")]
    [InlineData(HarnessOutcome.LlmCallFailed, "MODEL_CALL_FAILED")]
    [InlineData(HarnessOutcome.ToolPlatformFault, "TOOL_PLATFORM_FAULT")]
    [InlineData(HarnessOutcome.ResultSubmitted, "AGENT_REPORTED_FAILED")]
    [InlineData(HarnessOutcome.FinalAnswer, "NO_RESULT")]
    public void Classify_MapsEachOutcome_ToItsOwnCode(HarnessOutcome outcome, string expected) =>
        Assert.Equal(expected, CalleeFailureClassifier.Classify(Result(outcome), Left(5, 5)));

    /// <summary>A turn limit with the shared allowance spent is BUDGET_EXHAUSTED (the tree ran out), not the callee's own limit.</summary>
    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 0)]
    public void Classify_ATurnLimitWithASpentAllowance_IsBudgetExhausted(int turns, int toolCalls) =>
        Assert.Equal("BUDGET_EXHAUSTED", CalleeFailureClassifier.Classify(Result(HarnessOutcome.MaxIterationsExceeded), Left(turns, toolCalls)));

    /// <summary>A failed tool call with a login or credential code is the real cause whatever the callee did next (reported failed, no valid result, turn limit, platform fault).</summary>
    [Theory]
    [InlineData("LOGIN_REFUSED")]
    [InlineData("LOGIN_NOT_IN_VAULT")]
    [InlineData("LOGIN_NOT_CONFIGURED")]
    [InlineData("LOGIN_SOURCE_UNAVAILABLE")]
    [InlineData("LINK_LOGIN_INVALID")]
    [InlineData("credential_unavailable")]
    public void Classify_ALoginRefusalInsideTheCallee_IsCalleeLoginRefused(string toolCode)
    {
        foreach (var outcome in new[] { HarnessOutcome.ResultSubmitted, HarnessOutcome.ResultInvalid, HarnessOutcome.MaxIterationsExceeded, HarnessOutcome.ToolPlatformFault, HarnessOutcome.FinalAnswer })
        {
            Assert.Equal("CALLEE_LOGIN_REFUSED", CalleeFailureClassifier.Classify(Result(outcome, Call(false, toolCode)), Left(5, 5)));
        }
    }

    /// <summary>A succeeded call with a login-looking code, an unrelated failure code, or no code does not make a login refusal; a model failure keeps its own code even beside a login refusal.</summary>
    [Fact]
    public void Classify_OnlyAFailedLoginCode_CountsAsALoginRefusal()
    {
        Assert.Equal("AGENT_REPORTED_FAILED", CalleeFailureClassifier.Classify(Result(HarnessOutcome.ResultSubmitted, Call(true, "LOGIN_REFUSED")), Left(5, 5)));
        Assert.Equal("AGENT_REPORTED_FAILED", CalleeFailureClassifier.Classify(Result(HarnessOutcome.ResultSubmitted, Call(false, "tool_failed")), Left(5, 5)));
        Assert.Equal("AGENT_REPORTED_FAILED", CalleeFailureClassifier.Classify(Result(HarnessOutcome.ResultSubmitted, Call(false, null)), Left(5, 5)));
        Assert.Equal("MODEL_CALL_FAILED", CalleeFailureClassifier.Classify(Result(HarnessOutcome.LlmCallFailed, Call(false, "LOGIN_REFUSED")), Left(5, 5)));
    }

    /// <summary>Map: a valid non-failed submission is completed; a failed envelope is the generic fallback; an invalid one is the output mismatch; a login refusal beats a failed envelope.</summary>
    [Fact]
    public void Map_CompletedOnlyForAValidSubmission_ElseTheClassifiedCode()
    {
        var ok = new HarnessResult(HarnessOutcome.ResultSubmitted, null, null!, 2, null, null, "{\"status\":\"succeeded\",\"summary\":\"Done.\",\"result\":{\"answer\":\"x\"}}", null);
        var completed = LocalAgentCallTransport.Map(ok, Left(5, 5));
        Assert.Equal(AgentCallStates.Completed, completed.State);

        var failedEnvelope = ok with { SubmittedResultJson = "{\"status\":\"failed\",\"summary\":\"Could not.\"}" };
        var reported = LocalAgentCallTransport.Map(failedEnvelope, Left(5, 5));
        Assert.Equal((AgentCallStates.Failed, "AGENT_REPORTED_FAILED"), (reported.State, reported.RefusalCode));

        var login = LocalAgentCallTransport.Map(failedEnvelope with { ToolCalls = new[] { Call(false, "LOGIN_REFUSED") } }, Left(5, 5));
        Assert.Equal((AgentCallStates.Failed, "CALLEE_LOGIN_REFUSED"), (login.State, login.RefusalCode));

        var mismatch = LocalAgentCallTransport.Map(Result(HarnessOutcome.ResultInvalid), Left(5, 5));
        Assert.Equal((AgentCallStates.Failed, "AGENT_OUTPUT_MISMATCH"), (mismatch.State, mismatch.RefusalCode));
    }

    /// <summary>Every code a failed or refused call can carry has its own short plain message (only the unknown-code fallback is generic), fits the table's CHECK, and leaks nothing.</summary>
    [Theory]
    [InlineData("CALLEE_LOGIN_REFUSED")]
    [InlineData("CALLEE_ITERATION_LIMIT")]
    [InlineData("AGENT_OUTPUT_MISMATCH")]
    [InlineData("AGENT_REPORTED_FAILED")]
    [InlineData("BUDGET_EXHAUSTED")]
    [InlineData("TIMED_OUT")]
    [InlineData("AGENT_INPUT_MISMATCH")]
    [InlineData("DELEGATION_CYCLE")]
    [InlineData("DELEGATION_DEPTH")]
    [InlineData("LLM_BUDGET_EXCEEDED")]
    [InlineData("CONTEXT_LIMIT")]
    [InlineData("MODEL_CALL_FAILED")]
    public void MessageFor_EachCode_IsShortPlain_AndLeaksNothing(string code)
    {
        var message = DelegatedCallRunner.MessageFor(code, 3);

        Assert.NotEqual(DelegatedCallRunner.MessageFor("SOME_UNKNOWN_CODE", 3), message);
        Assert.InRange(message.Length, 20, 160);
        Assert.Matches("^[A-Z0-9_]{1,50}$", code);
        foreach (var forbidden in new[] { "scope", "secret", "password", "vault", "connection", "server=", "http", "credential", "token", "key", "{", "}" })
        {
            Assert.DoesNotContain(forbidden, message, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(Regex.IsMatch(message, @"[A-Za-z0-9+/]{32,}"));
    }
}
