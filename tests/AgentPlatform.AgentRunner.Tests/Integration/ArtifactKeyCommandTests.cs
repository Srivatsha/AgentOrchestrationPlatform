// File: ArtifactKeyCommandTests.cs
// The operator command that rotates artifact keys (build-connector-framework Q5, C38): --rewrap-artifact-keys and --artifact-kek-counts of the Runner
// host, run here against a real container built the way the Worker builds it, the real SQL rows and the real Local store. An artifact written under an
// old KEK is re-wrapped onto the new active KEK by the command (SQL only: the object file is not touched), then readable with a ring that no longer holds
// the old key. The command works across every tenant of the database, so the test asserts on its own artifact only.

using System.Security.Cryptography;
using System.Text.Json;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>The rotation command line.</summary>
public sealed class ArtifactKeyCommandTests
{
    private static ServiceProvider HostWith(string root, Dictionary<string, string?> keys, string active)
    {
        var settings = new Dictionary<string, string?> { ["Artifacts:Backend"] = "Local", ["Artifacts:Local:Root"] = root, ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = active };
        foreach (var (id, key) in keys)
        {
            settings["Artifacts:Encryption:KeyEncryptionKeys:" + id] = key;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddArtifactsForRunner(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), SqlTestSupport.ConnectionString, "Development");
        return services.BuildServiceProvider();
    }

    /// <summary>The command recognises its switches, refuses a host with no backend (exit 2), re-wraps an old-key artifact onto the active key without touching the object, and the artifact reads with a ring that holds only the new key.</summary>
    [Fact]
    public async Task RewrapCommand_MovesAnArtifactToTheActiveKey_AndOldKeyCanBeRemoved()
    {
        var oldId = "old-" + Guid.NewGuid().ToString("N")[..8];
        var newId = "new-" + Guid.NewGuid().ToString("N")[..8];
        var oldKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var newKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using var rig = await CreateAsync(
            (c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Items(120)),
            configure: new Dictionary<string, string?> { ["Artifacts:Encryption:KeyEncryptionKeys:" + oldId] = oldKey, ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = oldId });
        var artifactId = JsonDocument.Parse((await rig.CallAsync()).ResultJson!).RootElement.GetProperty("artifactId").GetGuid();
        var file = Directory.EnumerateFiles(rig.ArtifactRoot, artifactId.ToString("D") + ".bin", SearchOption.AllDirectories).Single();
        var bytesBefore = await File.ReadAllBytesAsync(file);
        Assert.Equal(oldId, await ScalarAsync("SELECT KekId FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));

        Assert.True(ArtifactKeyMaintenanceCommand.IsRequested(new[] { "--rewrap-artifact-keys" }));
        Assert.True(ArtifactKeyMaintenanceCommand.IsRequested(new[] { "--artifact-kek-counts" }));
        Assert.False(ArtifactKeyMaintenanceCommand.IsRequested(new[] { "--other" }));
        var noBackend = new ServiceCollection();
        noBackend.AddLogging();
        noBackend.AddArtifactsForRunner(new ConfigurationBuilder().Build(), SqlTestSupport.ConnectionString, "Development");
        await using (var disabled = noBackend.BuildServiceProvider())
        {
            Assert.Equal(2, await ArtifactKeyMaintenanceCommand.RunAsync(disabled, new[] { "--rewrap-artifact-keys" }));
        }

        await using (var rotating = HostWith(rig.ArtifactRoot, new Dictionary<string, string?> { [oldId] = oldKey, [newId] = newKey }, newId))
        {
            Assert.Equal(2, await ArtifactKeyMaintenanceCommand.RunAsync(rotating, new[] { "--rewrap-artifact-keys", "--max-rows=0" }));
            await ArtifactKeyMaintenanceCommand.RunAsync(rotating, new[] { "--rewrap-artifact-keys", "--max-rows=1000000" });
        }

        Assert.Equal(newId, await ScalarAsync("SELECT KekId FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Equal(bytesBefore, await File.ReadAllBytesAsync(file));
        await using var onlyNew = HostWith(rig.ArtifactRoot, new Dictionary<string, string?> { [newId] = newKey }, newId);
        var reader = onlyNew.GetRequiredService<IArtifactContentReader>();
        var row = await reader.FindReadableAsync(rig.World.TenantId, artifactId, default);
        Assert.Contains("\"records\"", System.Text.Encoding.UTF8.GetString(await reader.ReadPlaintextAsync(row!, default)), StringComparison.Ordinal);
    }
}
