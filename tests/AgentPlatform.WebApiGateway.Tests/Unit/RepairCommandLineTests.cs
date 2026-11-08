// File: RepairCommandLineTests.cs
// The run-status repair tool's argument guards (build-run-status-sync condition S3): dry run by default,
// an explicit connection string, and writing only with a matching database confirmation.

using AgentPlatform.WebApiGateway.RunStatusRepair;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Tests of <see cref="RepairCommandLine"/>.</summary>
public sealed class RepairCommandLineTests
{
    private const string Sync = "Server=.\\SRI;Database=AgentPlatformSync;Trusted_Connection=True;TrustServerCertificate=True;";
    // Built from the tool's own constant: this test is about the tool's shared-database guard, not about the test database in use.
    private static readonly string Dev = "Server=.\\SRI;Database=" + RepairCommandLine.SharedDevDatabase + ";Trusted_Connection=True;TrustServerCertificate=True;";

    /// <summary>With only a connection string the tool is a dry run.</summary>
    [Fact]
    public void ConnectionStringOnly_IsADryRun()
    {
        Assert.True(RepairCommandLine.TryParse(new[] { "--connection-string", Sync }, out var command, out _));
        Assert.False(command!.Apply);
        Assert.Equal("AgentPlatformSync", command.Database);
    }

    /// <summary>The tool has no default database: no connection string is refused.</summary>
    [Fact]
    public void NoConnectionString_IsRefused()
    {
        Assert.False(RepairCommandLine.TryParse(Array.Empty<string>(), out var command, out var error));
        Assert.Null(command);
        Assert.Contains("--connection-string is required", error);
    }

    /// <summary>Writing needs the database confirmed by name.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("AgentPlatformOther")]
    public void Apply_WithoutAMatchingConfirmation_IsRefused(string? confirm)
    {
        var args = new List<string> { "--connection-string", Sync, "--apply" };
        if (confirm is not null)
        {
            args.AddRange(new[] { "--confirm-database", confirm });
        }

        Assert.False(RepairCommandLine.TryParse(args.ToArray(), out _, out var error));
        Assert.Contains("--confirm-database AgentPlatformSync", error);
    }

    /// <summary>Apply with the matching confirmation is accepted.</summary>
    [Fact]
    public void Apply_WithTheMatchingConfirmation_IsAccepted()
    {
        Assert.True(RepairCommandLine.TryParse(new[] { "--connection-string", Sync, "--apply", "--confirm-database", "agentplatformsync" }, out var command, out _));
        Assert.True(command!.Apply);
    }

    /// <summary>The shared dev database needs one more explicit flag even when confirmed; a dry run there is fine.</summary>
    [Fact]
    public void SharedDevDatabase_NeedsAnExtraFlagToBeWritten()
    {
        Assert.False(RepairCommandLine.TryParse(new[] { "--connection-string", Dev, "--apply", "--confirm-database", RepairCommandLine.SharedDevDatabase }, out _, out var error));
        Assert.Contains("--allow-shared-database", error);
        Assert.True(RepairCommandLine.TryParse(new[] { "--connection-string", Dev }, out _, out _));
        Assert.True(RepairCommandLine.TryParse(new[] { "--connection-string", Dev, "--apply", "--confirm-database", RepairCommandLine.SharedDevDatabase, "--allow-shared-database" }, out _, out _));
    }

    /// <summary>An unknown flag is refused, not ignored.</summary>
    [Fact]
    public void UnknownArgument_IsRefused() =>
        Assert.False(RepairCommandLine.TryParse(new[] { "--connection-string", Sync, "--force" }, out _, out _));
}
