// File: StepAllowance.cs
// build-agents-as-tools (queue step 17.1b-1; ADR 0007 section 5, owner decision "Not reset"). The ONE counter of model turns and tool calls that a whole delegation tree shares:
// the step's top agent and every agent it calls, at any depth, spend from the same two numbers, and a callee can never be given more than is left. It is created once per step from the
// step's effective limits and handed to every nested Harness request through HarnessAgentOptions.Allowance.
// Thread safety: every change is an Interlocked compare-exchange loop, so the counters never go below zero and two callers can never both take the last unit.
// The type holds counts only: no run, tenant, prompt or secret.

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>A shared, thread-safe allowance of model turns and tool calls for one step's whole agent tree.</summary>
public sealed class StepAllowance
{
    private int _turns;
    private int _toolCalls;

    /// <summary>Creates the allowance.</summary>
    /// <param name="turns">The model turns (LLM calls) the whole tree may make; negative values count as zero.</param>
    /// <param name="toolCalls">The tool calls the whole tree may make (a delegated call counts as one of the caller's); negative values count as zero.</param>
    public StepAllowance(int turns, int toolCalls)
    {
        _turns = Math.Max(0, turns);
        _toolCalls = Math.Max(0, toolCalls);
    }

    /// <summary>Model turns not yet spent.</summary>
    public int RemainingTurns => Volatile.Read(ref _turns);

    /// <summary>Tool calls not yet spent.</summary>
    public int RemainingToolCalls => Volatile.Read(ref _toolCalls);

    /// <summary>Spends one model turn.</summary>
    /// <returns>True when a turn was left and is now spent; false when none is left (nothing changes).</returns>
    public bool TryConsumeTurn() => TryTake(ref _turns);

    /// <summary>Spends one tool call.</summary>
    /// <returns>True when a call was left and is now spent; false when none is left (nothing changes).</returns>
    public bool TryConsumeToolCall() => TryTake(ref _toolCalls);

    /// <summary>Takes one unit from a counter without ever going below zero.</summary>
    /// <param name="counter">The counter.</param>
    /// <returns>True when a unit was taken.</returns>
    /// <remarks>Steps: read the value; stop at zero; try to swap value for value-1; on a lost race read again.</remarks>
    private static bool TryTake(ref int counter)
    {
        while (true)
        {
            var current = Volatile.Read(ref counter);
            if (current <= 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref counter, current - 1, current) == current)
            {
                return true;
            }
        }
    }
}

/// <summary>Adds up the model usage of one agent run (tokens and cost), so a caller can record what that one run spent. Thread-safe.</summary>
public sealed class HarnessUsageTally
{
    private long _input;
    private long _output;
    private long _costMicros;

    /// <summary>Prompt (input) tokens so far.</summary>
    public long InputTokens => Interlocked.Read(ref _input);

    /// <summary>Completion (output) tokens so far.</summary>
    public long OutputTokens => Interlocked.Read(ref _output);

    /// <summary>Cost so far in US dollars.</summary>
    public decimal CostUsd => Interlocked.Read(ref _costMicros) / 1_000_000m;

    /// <summary>Adds one model call's usage.</summary>
    /// <param name="usage">The call's usage.</param>
    public void Add(TokenUsage usage)
    {
        Interlocked.Add(ref _input, usage.PromptTokens);
        Interlocked.Add(ref _output, usage.CompletionTokens);
        Interlocked.Add(ref _costMicros, (long)decimal.Round(usage.CostUsd * 1_000_000m));
    }

    /// <summary>Adds another tally into this one (a callee's usage is part of its caller's).</summary>
    /// <param name="other">The tally to add.</param>
    public void Add(HarnessUsageTally other)
    {
        Interlocked.Add(ref _input, other.InputTokens);
        Interlocked.Add(ref _output, other.OutputTokens);
        Interlocked.Add(ref _costMicros, Interlocked.Read(ref other._costMicros));
    }
}
