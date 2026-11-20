// File: RealArtifactStore.cs
// [DB] test support: the REAL artifact store exactly as the Runner composes it (AddArtifactsForRunner: SQL metadata in the test database, the local backend under a
// throwaway folder, envelope encryption with a throwaway key), wrapped by the real IntakeArtifactWriter, so the intake tests can prove what lands in
// artifacts.Artifacts and on disk (EI-C27) and scan the stored bytes for secrets (EI-C12). The folder is deleted on dispose.

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Infrastructure;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>The real artifact store over a throwaway local folder.</summary>
public sealed class RealArtifactStore : IDisposable
{
    private readonly ServiceProvider _provider;

    /// <summary>Creates the store.</summary>
    /// <remarks>Steps: a fresh folder; configuration with the Local backend and a random 32-byte key; AddArtifactsForRunner over the test database; resolve the writer and reader.</remarks>
    public RealArtifactStore()
    {
        Root = Path.Combine(AppContext.BaseDirectory, "intake-artifacts-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Root);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Artifacts:Backend"] = "Local",
            ["Artifacts:Local:Root"] = Root,
            ["Artifacts:Encryption:KeyEncryptionKeys:intake"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = "intake",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddArtifactsForRunner(configuration, IntakeHarness.ConnectionString, "Development");
        _provider = services.BuildServiceProvider();
        Reader = _provider.GetRequiredService<IArtifactContentReader>();
        Writer = new IntakeArtifactWriter(_provider.GetRequiredService<IArtifactWriter>());
    }

    /// <summary>The backend folder.</summary>
    public string Root { get; }

    /// <summary>The real intake artifact writer.</summary>
    public IIntakeArtifactWriter Writer { get; }

    /// <summary>The real content reader (decrypts).</summary>
    public IArtifactContentReader Reader { get; }

    /// <summary>Every stored file's bytes as Latin-1 text (a sink scan; the content is ciphertext).</summary>
    /// <returns>The concatenated text.</returns>
    public string StoredBytesText() =>
        string.Concat(Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Select(f => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(f))));

    /// <inheritdoc/>
    public void Dispose()
    {
        _provider.Dispose();
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, true);
        }
    }
}
