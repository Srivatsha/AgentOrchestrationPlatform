// File: OrchestrationConcurrencyOptionsTests.cs
// Unit tests for the Runner's Durable Task concurrency settings (AgentRunner:Orchestration:MaxConcurrentOrchestrations / MaxConcurrentActivities): the CPU-based defaults and
// their cap, explicit overrides, the plain refusal of out-of-range and non-numeric values, binding from configuration, the composition root refusing to start on a bad value, and (the wiring test) the
// values reaching the real SqlOrchestrationService's work-item limits.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using DurableTask.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

/// <summary>Tests for <see cref="OrchestrationConcurrencyOptions"/> and its wiring.</summary>
public sealed class OrchestrationConcurrencyOptionsTests
{
    /// <summary>Builds a configuration from key/value pairs.</summary>
    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value)).Build();

    /// <summary>Defaults are 4x and 8x the CPU count, each capped at 256 and never below 1.</summary>
    [Theory]
    [InlineData(1, 4, 8)]
    [InlineData(4, 16, 32)]
    [InlineData(8, 32, 64)]
    [InlineData(16, 64, 128)]
    [InlineData(32, 128, 256)]
    [InlineData(64, 256, 256)]
    [InlineData(512, 256, 256)]
    [InlineData(0, 4, 8)]
    public void Defaults_FollowCpuCount_AndAreCapped(int cpus, int orchestrations, int activities)
    {
        var effective = new OrchestrationConcurrencyOptions().Resolve(cpus);

        Assert.Equal(orchestrations, effective.MaxConcurrentOrchestrations);
        Assert.Equal(activities, effective.MaxConcurrentActivities);
        Assert.True(effective.OrchestrationsDefaulted);
        Assert.True(effective.ActivitiesDefaulted);
    }

    /// <summary>Whatever the machine, the defaults are always inside the allowed range (so a default can never refuse to start).</summary>
    [Fact]
    public void Defaults_AreAlwaysInsideTheAllowedRange()
    {
        for (var cpus = 1; cpus <= 2048; cpus++)
        {
            var effective = new OrchestrationConcurrencyOptions().Resolve(cpus);
            Assert.InRange(effective.MaxConcurrentOrchestrations, OrchestrationConcurrencyOptions.MinAllowed, OrchestrationConcurrencyOptions.MaxAllowed);
            Assert.InRange(effective.MaxConcurrentActivities, OrchestrationConcurrencyOptions.MinAllowed, OrchestrationConcurrencyOptions.MaxAllowed);
        }
    }

    /// <summary>An explicit value is used as given (not capped at the default cap), and only the setting that was given is marked configured.</summary>
    [Fact]
    public void Overrides_AreUsedAsGiven()
    {
        var effective = new OrchestrationConcurrencyOptions { MaxConcurrentOrchestrations = 7, MaxConcurrentActivities = 1024 }.Resolve(4);

        Assert.Equal(7, effective.MaxConcurrentOrchestrations);
        Assert.Equal(1024, effective.MaxConcurrentActivities);
        Assert.False(effective.OrchestrationsDefaulted);
        Assert.False(effective.ActivitiesDefaulted);

        var partial = new OrchestrationConcurrencyOptions { MaxConcurrentActivities = 12 }.Resolve(4);
        Assert.Equal(16, partial.MaxConcurrentOrchestrations);
        Assert.True(partial.OrchestrationsDefaulted);
        Assert.Equal(12, partial.MaxConcurrentActivities);
        Assert.False(partial.ActivitiesDefaulted);
    }

    /// <summary>An out-of-range explicit value is refused with a plain message that names the setting and the range.</summary>
    [Theory]
    [InlineData(0, null)]
    [InlineData(-5, null)]
    [InlineData(1025, null)]
    [InlineData(null, 0)]
    [InlineData(null, -1)]
    [InlineData(null, 5000)]
    public void OutOfRangeValues_AreRefused(int? orchestrations, int? activities)
    {
        var options = new OrchestrationConcurrencyOptions { MaxConcurrentOrchestrations = orchestrations, MaxConcurrentActivities = activities };

        var ex = Assert.Throws<InvalidOperationException>(() => options.Resolve(8));

        Assert.Contains("AgentRunner:Orchestration:", ex.Message, StringComparison.Ordinal);
        Assert.Contains("1 to 1024", ex.Message, StringComparison.Ordinal);
        Assert.Contains(orchestrations is not null ? "MaxConcurrentOrchestrations" : "MaxConcurrentActivities", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>The boundaries of the range are accepted.</summary>
    [Fact]
    public void RangeBoundaries_AreAccepted()
    {
        var low = new OrchestrationConcurrencyOptions { MaxConcurrentOrchestrations = 1, MaxConcurrentActivities = 1 }.Resolve(8);
        var high = new OrchestrationConcurrencyOptions { MaxConcurrentOrchestrations = 1024, MaxConcurrentActivities = 1024 }.Resolve(8);

        Assert.Equal((1, 1), (low.MaxConcurrentOrchestrations, low.MaxConcurrentActivities));
        Assert.Equal((1024, 1024), (high.MaxConcurrentOrchestrations, high.MaxConcurrentActivities));
    }

    /// <summary>The settings bind from the AgentRunner:Orchestration configuration section; unset means null (the default).</summary>
    [Fact]
    public void Binds_FromTheConfigurationSection()
    {
        var bound = new OrchestrationConcurrencyOptions();
        Config(("AgentRunner:Orchestration:MaxConcurrentActivities", "48")).GetSection(OrchestrationConcurrencyOptions.SectionName).Bind(bound);

        Assert.Null(bound.MaxConcurrentOrchestrations);
        Assert.Equal(48, bound.MaxConcurrentActivities);
    }

    /// <summary>The composition root refuses to start on an out-of-range value, before anything is resolved.</summary>
    [Fact]
    public void CompositionRoot_RefusesAnOutOfRangeValue()
    {
        var services = new ServiceCollection();
        var configuration = Config(("AgentRunner:Orchestration:MaxConcurrentActivities", "5000"));

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddAgentRunnerInfrastructureCore(configuration, "Development"));

        Assert.Contains("MaxConcurrentActivities", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>The composition root registers the validated effective values for the start-up log line.</summary>
    [Fact]
    public void CompositionRoot_RegistersTheEffectiveValues()
    {
        var services = new ServiceCollection();
        var configuration = Config(("AgentRunner:Orchestration:MaxConcurrentOrchestrations", "9"));

        services.AddAgentRunnerInfrastructureCore(configuration, "Development");

        var registered = services.Single(d => d.ServiceType == typeof(EffectiveOrchestrationConcurrency));
        var effective = Assert.IsType<EffectiveOrchestrationConcurrency>(registered.ImplementationInstance);
        Assert.Equal(9, effective.MaxConcurrentOrchestrations);
        Assert.False(effective.OrchestrationsDefaulted);
        Assert.True(effective.ActivitiesDefaulted);
        Assert.InRange(effective.MaxConcurrentActivities, 1, 256);
    }

    /// <summary>Composition-level boundaries: 0, 1025 and a non-numeric value are each refused with a plain message naming the key, for either setting.</summary>
    [Theory]
    [InlineData("MaxConcurrentOrchestrations", "0")]
    [InlineData("MaxConcurrentOrchestrations", "1025")]
    [InlineData("MaxConcurrentOrchestrations", "abc")]
    [InlineData("MaxConcurrentActivities", "0")]
    [InlineData("MaxConcurrentActivities", "1025")]
    [InlineData("MaxConcurrentActivities", "abc")]
    public void CompositionRoot_RefusesBoundaryAndNonNumericValues(string key, string value)
    {
        var services = new ServiceCollection();
        var configuration = Config(($"AgentRunner:Orchestration:{key}", value));

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddAgentRunnerInfrastructureCore(configuration, "Development"));

        Assert.Contains("AgentRunner:Orchestration:", ex.Message, StringComparison.Ordinal);
        Assert.Contains("1 to 1024", ex.Message, StringComparison.Ordinal);
        Assert.Contains("MaxConcurrent", ex.Message, StringComparison.Ordinal);
        if (value == "abc")
        {
            Assert.Contains("whole number", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Failed to convert", ex.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(key, ex.Message, StringComparison.Ordinal);
            Assert.Contains($"is {value}", ex.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>An empty string behaves as unset: the CPU-based default applies (documented behaviour of the configuration binder, pinned here).</summary>
    [Fact]
    public void EmptyString_BehavesAsUnset_AndUsesTheDefault()
    {
        var options = OrchestrationConcurrencyOptions.Bind(Config(
            ("AgentRunner:Orchestration:MaxConcurrentOrchestrations", ""),
            ("AgentRunner:Orchestration:MaxConcurrentActivities", "")));

        Assert.Null(options.MaxConcurrentOrchestrations);
        Assert.Null(options.MaxConcurrentActivities);
        var effective = options.Resolve(4);
        Assert.Equal((16, 32), (effective.MaxConcurrentOrchestrations, effective.MaxConcurrentActivities));
        Assert.True(effective.OrchestrationsDefaulted);
        Assert.True(effective.ActivitiesDefaulted);
    }

    /// <summary>
    /// The configured values reach the real SqlOrchestrationService (so deleting the settings lines in the composition root fails this test). Constructing the service does not connect to SQL;
    /// the connection string names a host that does not exist.
    /// </summary>
    [Fact]
    public void CompositionRoot_AppliesTheLimitsToTheRealSqlOrchestrationService()
    {
        var services = new ServiceCollection();
        var configuration = Config(
            ("ConnectionStrings:AgentRunner", "Server=tcp:127.0.0.1,1;Database=NotUsed;Integrated Security=true;TrustServerCertificate=True;"),
            ("AgentRunner:Orchestration:MaxConcurrentOrchestrations", "9"),
            ("AgentRunner:Orchestration:MaxConcurrentActivities", "48"));
        services.AddAgentRunnerInfrastructureCore(configuration, "Development");

        using var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<SqlOrchestrationService>();

        Assert.Equal(9, service.MaxConcurrentTaskOrchestrationWorkItems);
        Assert.Equal(48, service.MaxConcurrentTaskActivityWorkItems);
    }
}
