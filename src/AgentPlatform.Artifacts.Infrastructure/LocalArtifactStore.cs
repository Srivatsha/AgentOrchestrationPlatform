// File: LocalArtifactStore.cs
// The Local (folder) backend of the artifact store (build-connector-framework D8, C37). Development and small deployments; refused when
// the environment is Production unless Artifacts:Local:AllowInProduction is true. Stores ciphertext only. Every path is resolved through
// ResolveContained: Path.GetFullPath(root + key) must start with the root plus a separator, or the call is refused (C37). An
// ArtifactKey cannot hold traversal text, so this check is the second wall behind the first.

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;

namespace AgentPlatform.Artifacts.Infrastructure;

/// <summary>Stores artifact ciphertext as files under one root folder.</summary>
public sealed class LocalArtifactStore : IArtifactStore
{
    private readonly string _root;

    /// <summary>Creates the store and the root folder.</summary>
    /// <param name="root">The root folder; created when missing.</param>
    /// <exception cref="InvalidOperationException">When the root is empty.</exception>
    public LocalArtifactStore(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new InvalidOperationException("Artifacts:Local:Root is required for the Local backend.");
        }

        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    /// <summary>Resolves a relative key under the root and refuses anything that lands outside it (C37).</summary>
    /// <param name="root">The full root path.</param>
    /// <param name="relativePath">The relative key path.</param>
    /// <returns>The full file path inside the root.</returns>
    /// <exception cref="InvalidOperationException">When the resolved path is not inside the root.</exception>
    public static string ResolveContained(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root);
        var rootWithSeparator = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The artifact path is outside the store root.");
        }

        return full;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the contained path and create its folder.
    /// 2. Write a temporary file next to it, then move it into place (a reader never sees a half-written file).
    /// </remarks>
    public async Task<long> PutAsync(ArtifactKey key, byte[] ciphertext, CancellationToken cancellationToken)
    {
        var path = ResolveContained(_root, key.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temp, ciphertext, cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
        return new FileInfo(path).Length;
    }

    /// <inheritdoc/>
    public async Task<byte[]?> GetAsync(ArtifactKey key, CancellationToken cancellationToken)
    {
        var path = ResolveContained(_root, key.RelativePath);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <inheritdoc/>
    public Task DeleteAsync(ArtifactKey key, CancellationToken cancellationToken)
    {
        var path = ResolveContained(_root, key.RelativePath);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }
}
