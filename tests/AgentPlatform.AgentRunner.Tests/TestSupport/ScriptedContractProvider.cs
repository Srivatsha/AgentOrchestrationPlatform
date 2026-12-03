// File: ScriptedContractProvider.cs
// A real, hand-written ILlmProviderClient for the agent contract tests (ADR 0002): a scripted fake model that, per call, returns either plain text or a tool call
// (usually submit_result), chosen by a function of the request and the call index, and records every request it received (so a test can assert what the model was
// offered: the tool schemas, the messages, and how many calls were made, for example ZERO when the input failed validation). It replaces the stock
// FakeLlmProviderClient in the real composition (see Replace) so the real Gateway, routing, redaction, cost ledger and Harness all still run.
// It is a double only for the model, which has no key in this environment; nothing else is faked.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Collections.Concurrent;
using System.Text.Json;
using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.DependencyInjection;

/// <summary>A scripted model: what it answers is a function of the request and the call number.</summary>
public sealed class ScriptedContractProvider : ILlmProviderClient
{
    private readonly Func<LlmRequest, int, Reply> _script;
    private readonly ConcurrentQueue<LlmRequest> _received = new();
    private int _calls;

    /// <summary>What the scripted model answers: a text, or one tool call.</summary>
    /// <param name="Text">The text answer (used when <paramref name="ToolName"/> is null).</param>
    /// <param name="ToolName">The tool to call, or null to answer in text.</param>
    /// <param name="ArgumentsJson">The tool call's arguments as JSON text.</param>
    public sealed record Reply(string Text, string? ToolName = null, string? ArgumentsJson = null);

    /// <summary>A reply that calls submit_result with the given envelope.</summary>
    /// <param name="envelopeJson">The envelope JSON.</param>
    /// <returns>The reply.</returns>
    public static Reply Submit(string envelopeJson) => new(string.Empty, "submit_result", envelopeJson);

    /// <summary>A reply that calls any tool.</summary>
    /// <param name="name">The tool name.</param>
    /// <param name="argumentsJson">The arguments JSON.</param>
    /// <returns>The reply.</returns>
    public static Reply Call(string name, string argumentsJson) => new(string.Empty, name, argumentsJson);

    /// <summary>A plain text reply.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The reply.</returns>
    public static Reply Say(string text) => new(text);

    /// <summary>Creates the provider.</summary>
    /// <param name="script">Chooses the reply from the request and the zero-based call number.</param>
    public ScriptedContractProvider(Func<LlmRequest, int, Reply> script) => _script = script;

    /// <summary>Creates a provider that plays a fixed list of replies in order (the last repeats).</summary>
    /// <param name="replies">The replies.</param>
    public ScriptedContractProvider(params Reply[] replies) : this((_, i) => replies[Math.Min(i, replies.Length - 1)])
    {
    }

    /// <inheritdoc/>
    public string ProviderId => "fake-provider";

    /// <inheritdoc/>
    public bool RequiresApiKey => false;

    /// <summary>Optional async hook awaited before every reply (request, call index, the call's cancellation token); a test uses it to make the model slow.</summary>
    public Func<LlmRequest, int, CancellationToken, Task>? BeforeReply { get; set; }

    /// <summary>Every request received, in order.</summary>
    public IReadOnlyList<LlmRequest> Received => _received.ToArray();

    /// <summary>How many calls were made.</summary>
    public int CallCount => _calls;

    /// <inheritdoc/>
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        _received.Enqueue(request);
        var index = Interlocked.Increment(ref _calls) - 1;
        if (BeforeReply is not null)
        {
            await BeforeReply(request, index, ct).ConfigureAwait(false);
        }

        var reply = _script(request, index);
        var toolCalls = reply.ToolName is null
            ? null
            : JsonSerializer.Serialize(new[] { new { id = $"scripted-{index + 1}", name = reply.ToolName, argumentsJson = reply.ArgumentsJson ?? "{}" } });
        return new LlmResponse(
            ProviderId, "scripted-v1", reply.ToolName is null ? reply.Text : string.Empty, 20, 10, TimeSpan.FromMilliseconds(5), 0.0001m, BudgetStatus.Ok, ToolCallsJson: toolCalls);
    }

    /// <summary>Slots this provider into a composition in place of the stock fake provider.</summary>
    /// <param name="services">The service collection the real composition filled.</param>
    /// <param name="provider">The scripted provider.</param>
    public static void Replace(IServiceCollection services, ScriptedContractProvider provider)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(ILlmProviderClient) && d.ImplementationInstance is FakeLlmProviderClient).ToList())
        {
            services.Remove(descriptor);
        }

        services.AddSingleton<ILlmProviderClient>(provider);
    }
}
