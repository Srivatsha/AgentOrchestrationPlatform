// File: LlmGatewayClientAdapterToolCallTests.cs
// Proves the Runner's LLM adapter forwards a provider's tool calls to the Harness only when the request
// offered tool schemas. A harness.turn request offers none, so tool calls on its response are dropped
// here and the long-dead harness.turn tool path into ToolkitInvokerAdapter stays dead. No database: the
// real adapter runs over a stub ILlmGateway resolved from a minimal service provider.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GatewayDtos = AgentPlatform.LlmGateway.Application.Dtos;
using HarnessModels = AgentPlatform.AgentHarness.Application.Models;

/// <summary>Tool-call forwarding rules of the Runner's LLM Gateway adapter.</summary>
public sealed class LlmGatewayClientAdapterToolCallTests
{
    private const string ToolCalls = "[{\"id\":\"c1\",\"name\":\"anything\",\"argumentsJson\":\"{}\"}]";

    /// <summary>A gateway that always answers with a tool call payload.</summary>
    private sealed class ToolCallingGateway : ILlmGateway
    {
        /// <summary>Returns a successful response carrying tool calls.</summary>
        /// <param name="request">The request (unused).</param>
        /// <param name="ct">Cancellation token (unused).</param>
        /// <returns>The canned response.</returns>
        public Task<GatewayDtos.LlmResponse> CompleteAsync(GatewayDtos.LlmRequest request, CancellationToken ct) =>
            Task.FromResult(new GatewayDtos.LlmResponse("p", "m", "text", 1, 1, TimeSpan.Zero, 0m, BudgetStatus.Ok, ToolCallsJson: ToolCalls));
    }

    /// <summary>Runs the real adapter over the stub gateway for a request with the given schemas.</summary>
    /// <param name="schemas">The tool schemas the request offers.</param>
    /// <returns>The adapter's response.</returns>
    private static async Task<HarnessModels.LlmResponse> CompleteAsync(string[] schemas)
    {
        var services = new ServiceCollection();
        services.AddScoped<ILlmGateway, ToolCallingGateway>();
        await using var provider = services.BuildServiceProvider();
        ILlmClient adapter = new LlmGatewayClientAdapter(provider.GetRequiredService<IServiceScopeFactory>());

        return await adapter.CompleteAsync(
            new HarnessModels.LlmRequest(Guid.NewGuid(), "n1", Guid.NewGuid(), "prompt", schemas, new Dictionary<string, string>()),
            CancellationToken.None);
    }

    /// <summary>With no tool schemas offered (harness.turn), tool calls on the provider response are not forwarded.</summary>
    [Fact]
    public async Task NoSchemasOffered_ToolCallsAreDropped()
    {
        var response = await CompleteAsync(Array.Empty<string>());

        Assert.Null(response.RawToolCallPayload);
        Assert.Equal("text", response.AssistantText);
    }

    /// <summary>With tool schemas offered (agent runs), tool calls are forwarded.</summary>
    [Fact]
    public async Task SchemasOffered_ToolCallsAreForwarded()
    {
        var response = await CompleteAsync(new[] { "{\"name\":\"lookup\"}" });

        Assert.Equal(ToolCalls, response.RawToolCallPayload);
    }
}
