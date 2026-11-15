// File: RequireProjectKeysRoutingTests.cs
// Unit tests (no database) of two routing-policy guarantees from the provider-key follow-ups:
//   R1: with the tenant's "require project keys" switch on, a key-free provider (the fake) is never eligible, wherever it
//       sits in the chain, and is never invoked; the switch is read once per call before the loop; an unreadable switch fails
//       the call; with the switch off the fake still answers.
//   K4: a provider-key decryption failure is a call error: nothing falls back to the next chain entry or the fake provider.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class RequireProjectKeysRoutingTests
{
    /// <summary>Builds a classification request, optionally scoped to a project.</summary>
    private static LlmRequest Request(Guid? projectId = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", "hi") }, ProjectId: projectId);

    /// <summary>Builds the routing policy over the chain, clients, resolver and settings given.</summary>
    private static DefaultModelRoutingPolicy Policy(
        RoutingTableEntry[] chain, ILlmProviderClient[] clients, IProviderKeyResolver resolver, FixedSettingsStore settings, ConfigurableCircuitBreakerGate? gate = null) =>
        new(new FixedRoutingTableProvider(chain), gate ?? new ConfigurableCircuitBreakerGate(), new FixedProviderRegistry(clients), resolver, settings, NullLogger<DefaultModelRoutingPolicy>.Instance);

    /// <summary>R1: [fake] alone under the switch is refused with ProviderKeyMissing, and the fake is never handed out.</summary>
    [Fact]
    public async Task R1_FakeAlone_WithSwitchOn_IsRefused()
    {
        var fake = new FakeLlmProviderClient("fake");
        var settings = new FixedSettingsStore(true);
        var policy = Policy(new[] { new RoutingTableEntry("fake", "m") }, new ILlmProviderClient[] { fake }, new ScriptedKeyResolver(Array.Empty<string>()), settings);

        var ex = await Assert.ThrowsAsync<ProviderKeyMissingException>(() => policy.ResolveAsync(Request(Guid.NewGuid())));

        Assert.True(ex.ProjectKeyRequired);
        Assert.Empty(fake.ReceivedRequests);
        Assert.Equal(1, settings.Reads);
    }

    /// <summary>R1: [fake, openai-with-project-key] under the switch skips the fake and uses openai.</summary>
    [Fact]
    public async Task R1_FakeFirst_ThenKeyedProviderWithProjectKey_UsesTheKeyedProvider()
    {
        var fake = new FakeLlmProviderClient("fake");
        var openai = new KeyedStubProviderClient("openai");
        var policy = Policy(
            new[] { new RoutingTableEntry("fake", "m1"), new RoutingTableEntry("openai", "m2") },
            new ILlmProviderClient[] { fake, openai }, new ScriptedKeyResolver(new[] { "openai" }), new FixedSettingsStore(true));

        var route = await policy.ResolveAsync(Request(Guid.NewGuid()));

        Assert.Same(openai, route.Client);
        Assert.NotNull(route.Key);
    }

    /// <summary>R1: [openai circuit-open, fake] under the switch ends ProviderKeyMissing, and the fake is not invoked.</summary>
    [Fact]
    public async Task R1_KeyedProviderCircuitOpen_ThenFake_IsRefusedWithoutTheFake()
    {
        var fake = new FakeLlmProviderClient("fake");
        var openai = new KeyedStubProviderClient("openai");
        var gate = new ConfigurableCircuitBreakerGate();
        gate.MarkOpen("openai");
        var policy = Policy(
            new[] { new RoutingTableEntry("openai", "m1"), new RoutingTableEntry("fake", "m2") },
            new ILlmProviderClient[] { fake, openai }, new ScriptedKeyResolver(new[] { "openai" }), new FixedSettingsStore(true), gate);

        await Assert.ThrowsAsync<ProviderKeyMissingException>(() => policy.ResolveAsync(Request(Guid.NewGuid())));

        Assert.Empty(fake.ReceivedRequests);
        Assert.False(openai.Invoked);
    }

    /// <summary>R1: a call with no project id under the switch is refused, even for the fake.</summary>
    [Fact]
    public async Task R1_CallWithNoProjectId_WithSwitchOn_IsRefused()
    {
        var fake = new FakeLlmProviderClient("fake");
        var policy = Policy(new[] { new RoutingTableEntry("fake", "m") }, new ILlmProviderClient[] { fake }, new ScriptedKeyResolver(Array.Empty<string>()), new FixedSettingsStore(true));

        await Assert.ThrowsAsync<ProviderKeyMissingException>(() => policy.ResolveAsync(Request(projectId: null)));
    }

    /// <summary>R1: a failed read of the switch fails the call (no guess either way).</summary>
    [Fact]
    public async Task R1_UnreadableSwitch_FailsTheCall()
    {
        var fake = new FakeLlmProviderClient("fake");
        var policy = Policy(new[] { new RoutingTableEntry("fake", "m") }, new ILlmProviderClient[] { fake }, new ScriptedKeyResolver(Array.Empty<string>()), new FixedSettingsStore(false, throws: true));

        await Assert.ThrowsAsync<InvalidOperationException>(() => policy.ResolveAsync(Request(Guid.NewGuid())));
    }

    /// <summary>R1 regression: with the switch off, [fake] answers as before.</summary>
    [Fact]
    public async Task R1_SwitchOff_FakeAnswers()
    {
        var fake = new FakeLlmProviderClient("fake");
        var policy = Policy(new[] { new RoutingTableEntry("fake", "m") }, new ILlmProviderClient[] { fake }, new ScriptedKeyResolver(Array.Empty<string>()), new FixedSettingsStore(false));

        var route = await policy.ResolveAsync(Request());

        Assert.Same(fake, route.Client);
    }

    /// <summary>K4: a decryption failure for the first keyed entry propagates; the next keyed entry and the fake are not used.</summary>
    [Fact]
    public async Task K4_DecryptionFailure_DoesNotFallBackToNextEntryOrFake()
    {
        var fake = new FakeLlmProviderClient("fake");
        var anthropic = new KeyedStubProviderClient("anthropic");
        var openai = new KeyedStubProviderClient("openai");
        var policy = Policy(
            new[] { new RoutingTableEntry("anthropic", "m1"), new RoutingTableEntry("openai", "m2"), new RoutingTableEntry("fake", "m3") },
            new ILlmProviderClient[] { fake, anthropic, openai },
            new ScriptedKeyResolver(new[] { "openai" }, failWith: new ProviderKeyDecryptionException()),
            new FixedSettingsStore(false));

        await Assert.ThrowsAsync<ProviderKeyDecryptionException>(() => policy.ResolveAsync(Request(Guid.NewGuid())));

        Assert.Empty(fake.ReceivedRequests);
        Assert.False(anthropic.Invoked);
        Assert.False(openai.Invoked);
    }
}
