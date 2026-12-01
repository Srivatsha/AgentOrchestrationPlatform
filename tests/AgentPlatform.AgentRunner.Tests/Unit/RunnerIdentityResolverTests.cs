// File: RunnerIdentityResolverTests.cs
// Pins the Runner identity rules of build-run-origin: the Runner ID is stable across restarts (a persisted file under the data folder),
// a configured AgentRunner:RunnerId wins and is never written to the file, a bad configured value stops the host, and a damaged file is
// replaced. Uses a throwaway folder under the temp directory, never the repository.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using Microsoft.Extensions.Configuration;

using Xunit;

/// <summary>Runner ID stability, override and validation.</summary>
public sealed class RunnerIdentityResolverTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "runner-id-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>Removes the throwaway folder.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private IConfiguration Config(string? runnerId = null)
    {
        var values = new Dictionary<string, string?> { [RunnerIdentityResolver.DataFolderKey] = _folder };
        if (runnerId is not null)
        {
            values[RunnerIdentityResolver.RunnerIdKey] = runnerId;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    /// <summary>Two start-ups with no configured ID read the same persisted value.</summary>
    [Fact]
    public void RunnerId_IsStableAcrossRestarts()
    {
        var first = RunnerIdentityResolver.Resolve(Config());
        var second = RunnerIdentityResolver.Resolve(Config());

        Assert.Equal(first.RunnerId, second.RunnerId);
        Assert.StartsWith("runner-", first.RunnerId);
        Assert.Equal(first.RunnerId, File.ReadAllText(Path.Combine(_folder, RunnerIdentityResolver.RunnerIdFileName)).Trim());
    }

    /// <summary>The identity names the machine and the OS account of this process.</summary>
    [Fact]
    public void Identity_CarriesMachineAndAccount()
    {
        var identity = RunnerIdentityResolver.Resolve(Config());

        Assert.Equal(Environment.MachineName, identity.MachineName);
        Assert.EndsWith(Environment.UserName, identity.RunAsAccount);
    }

    /// <summary>A configured ID wins over the file and does not create one.</summary>
    [Fact]
    public void ConfiguredRunnerId_Wins_AndIsNotPersisted()
    {
        var persisted = RunnerIdentityResolver.Resolve(Config()).RunnerId;
        var configured = RunnerIdentityResolver.Resolve(Config("runner-east-01"));

        Assert.Equal("runner-east-01", configured.RunnerId);
        Assert.NotEqual(persisted, configured.RunnerId);
        Assert.Equal(persisted, File.ReadAllText(Path.Combine(_folder, RunnerIdentityResolver.RunnerIdFileName)).Trim());
    }

    /// <summary>A configured ID with characters outside letters, digits, dot, underscore and hyphen is refused.</summary>
    [Theory]
    [InlineData("has space")]
    [InlineData("a/b")]
    [InlineData("x;drop")]
    public void ConfiguredRunnerId_WithBadCharacters_IsRefused(string bad)
    {
        Assert.Throws<InvalidOperationException>(() => RunnerIdentityResolver.Resolve(Config(bad)));
    }

    /// <summary>A damaged ID file is replaced by a fresh valid ID, which then stays.</summary>
    [Fact]
    public void DamagedFile_IsReplaced_AndThenStable()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, RunnerIdentityResolver.RunnerIdFileName), "not valid!!");

        var first = RunnerIdentityResolver.Resolve(Config());
        var second = RunnerIdentityResolver.Resolve(Config());

        Assert.StartsWith("runner-", first.RunnerId);
        Assert.Equal(first.RunnerId, second.RunnerId);
    }
}
