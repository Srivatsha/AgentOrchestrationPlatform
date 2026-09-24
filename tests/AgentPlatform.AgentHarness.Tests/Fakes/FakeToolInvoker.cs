// File: a real, hand-written fake IToolInvoker that always succeeds trivially and counts its
// own calls - used by tests that need a tool call to "work" without depending on the real Agent
// Toolkit (a concurrent sibling chunk, per this chunk's own dependency note: code against the
// interface, not the implementation).

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentHarness.Tests.Fakes;

/// <summary>A fake <see cref="IToolInvoker"/> that always succeeds with a fixed result payload.</summary>
public sealed class FakeToolInvoker : IToolInvoker
{
    /// <summary>How many times <see cref="InvokeAsync"/> has been called.</summary>
    public int CallCount { get; private set; }

    /// <summary>
    /// Returns a successful, fixed result for any tool call.
    /// </summary>
    /// <param name="request">The tool call to invoke.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A successful <see cref="ToolInvocationResult"/> echoing the call's id.</returns>
    public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CallCount++;
        return Task.FromResult(new ToolInvocationResult(request.ToolCallId, true, "{\"ok\":true}", ToolInvocationErrorKind.None));
    }
}
