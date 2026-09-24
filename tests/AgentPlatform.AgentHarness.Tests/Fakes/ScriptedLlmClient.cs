// File: a real, hand-written fake ILlmClient that plays back a pre-scripted sequence of
// responses, one per call, and counts exactly how many calls it actually received - the fake
// this chunk's own SKILL.md DoD requires ("tested with a fake ILlmClient returning scripted
// tool-call sequences, including a runaway sequence"). It is not a mock framework stub: every
// assertion in the tests that use it reads this class's own real, incremented CallCount field,
// so a test can prove the harness made exactly as many calls as the ceiling allows, not more.

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentHarness.Tests.Fakes;

/// <summary>
/// A fake <see cref="ILlmClient"/> that returns one scripted <see cref="LlmResponse"/> per call,
/// repeating the last scripted response if called more times than it was scripted for.
/// </summary>
public sealed class ScriptedLlmClient : ILlmClient
{
    private readonly IReadOnlyList<LlmResponse> _script;

    /// <summary>How many times <see cref="CompleteAsync"/> has actually been called — the load-bearing assertion point for the runaway-loop test.</summary>
    public int CallCount { get; private set; }

    /// <summary>Every request this client actually received, in call order — lets a test inspect exactly what prompt text reached the "model."</summary>
    public List<LlmRequest> ReceivedRequests { get; } = new();

    /// <summary>
    /// Creates a scripted client.
    /// </summary>
    /// <param name="script">The responses to return, in call order.</param>
    public ScriptedLlmClient(IReadOnlyList<LlmResponse> script)
    {
        if (script.Count == 0)
        {
            throw new ArgumentException("A scripted client needs at least one scripted response.", nameof(script));
        }

        _script = script;
    }

    /// <summary>
    /// Convenience factory for a client that always returns the same response — used by tests
    /// that need an infinite, never-terminating tool-call sequence (the runaway-loop test).
    /// </summary>
    /// <param name="response">The response to return on every call.</param>
    /// <returns>A <see cref="ScriptedLlmClient"/> that repeats <paramref name="response"/> forever.</returns>
    public static ScriptedLlmClient Repeating(LlmResponse response) => new(new[] { response });

    /// <summary>
    /// Returns the next scripted response, real-incrementing <see cref="CallCount"/> first so a
    /// test can assert the exact number of calls made even if it inspects the count mid-test.
    /// </summary>
    /// <param name="request">The request received — recorded, not otherwise inspected.</param>
    /// <param name="ct">Cancellation token — honored, so a test can prove the harness observes it.</param>
    /// <returns>The next scripted response, or the last one repeated if the script is exhausted.</returns>
    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ReceivedRequests.Add(request);
        var index = Math.Min(CallCount, _script.Count - 1);
        CallCount++;
        return Task.FromResult(_script[index]);
    }
}
