// File: ServiceKeyBootstrap.cs
// Decides, at Runner startup, where the service-token private key comes from (build-platform-api-consolidation).
//
// The rule has two halves, each pinned by a test:
//  - OUTSIDE Development the Runner NEVER generates a key. A private key must be configured (ServiceAuth:PrivateKeyPem, or
//    ServiceAuth:PrivateKeyPath naming an existing file, normally a mounted secret); without one the host refuses to start
//    (fail closed at startup, not at the first run that needs a token).
//  - In Development, and only there, when no key is configured the Runner generates a fresh RSA 2048 key pair ONCE into a
//    directory (private.pem and public.pem) and points ServiceAuth:PrivateKeyPath at it. The directory is the git-ignored
//    scripts/.logs/service-keys under the repository root (or ServiceAuth:DevKeyDirectory). The Platform API reads the
//    matching public.pem through ServiceAuth:PublicKeyPath. No key is ever committed to the repository, even a dev one.
//
// Why the Runner generates (not the dev script): it is the only holder of the private key, so the key is created by the process
// that owns it, with the same code on every OS, and the rule "never outside Development" is one unit-testable method rather than
// script logic. The dev script only waits for public.pem to appear before it starts the Platform API.
// The private key is never logged; only the directory is.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Security.Cryptography;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

/// <summary>Resolves or (Development only) generates the Runner's service-token signing key at startup.</summary>
public static class ServiceKeyBootstrap
{
    /// <summary>The private key file name inside the dev key directory.</summary>
    public const string PrivateKeyFileName = "private.pem";

    /// <summary>The public key file name inside the dev key directory (what the Platform API loads).</summary>
    public const string PublicKeyFileName = "public.pem";

    /// <summary>The configuration key that overrides the dev key directory.</summary>
    public const string DevKeyDirectoryKey = "ServiceAuth:DevKeyDirectory";

    /// <summary>
    /// Ensures a private key is configured, generating one only in Development.
    /// </summary>
    /// <typeparam name="TConfiguration">A configuration that is both readable and extensible (the host's ConfigurationManager).</typeparam>
    /// <param name="configuration">The Runner configuration; in Development the generated key's path is added to it in memory.</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <param name="logger">Receives the (path only) log lines.</param>
    /// <returns>The path of the generated or reused dev private key, or null when a key was already configured.</returns>
    /// <exception cref="InvalidOperationException">No key is configured and the environment is not Development.</exception>
    /// <remarks>
    /// Steps:
    /// 1. A configured ServiceAuth:PrivateKeyPem, or a PrivateKeyPath naming an existing file, wins: nothing is generated.
    /// 2. Not Development: throw (never generate).
    /// 3. Development: pick the directory, reuse private.pem if present, else generate a 2048-bit pair and write both files.
    /// 4. Point ServiceAuth:PrivateKeyPath at the private file (in-memory configuration only).
    /// </remarks>
    public static string? EnsureConfigured<TConfiguration>(TConfiguration configuration, bool isDevelopment, ILogger? logger = null)
        where TConfiguration : IConfigurationBuilder, IConfiguration
    {
        if (AgentPlatform.Secrets.Application.SecretsSeamExtensions.IsSeamActive(configuration, isDevelopment))
        {
            // build-vault-secrets: the private key is read from the secrets provider (service-auth/runner-private-key) by ServiceTokenIssuer;
            // nothing is generated or read from configuration on this path.
            return null;
        }

        var pem = configuration["ServiceAuth:PrivateKeyPem"];
        var path = configuration["ServiceAuth:PrivateKeyPath"];
        if (!string.IsNullOrWhiteSpace(pem) || (!string.IsNullOrWhiteSpace(path) && File.Exists(path)))
        {
            return null;
        }

        if (!isDevelopment)
        {
            throw new InvalidOperationException(
                "No service-token private key is configured. Set ServiceAuth:PrivateKeyPem or ServiceAuth:PrivateKeyPath (a mounted secret file) before this host starts; the Runner generates a key only in Development.");
        }

        var directory = configuration[DevKeyDirectoryKey];
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = DefaultDevKeyDirectory();
        }

        Directory.CreateDirectory(directory);
        var privatePath = Path.Combine(directory, PrivateKeyFileName);
        var publicPath = Path.Combine(directory, PublicKeyFileName);
        if (!File.Exists(privatePath) || !File.Exists(publicPath))
        {
            using var rsa = RSA.Create(2048);
            // Write the private key first and the public key last: the Platform API waits for public.pem, so when it appears
            // the matching private key is already in place.
            File.WriteAllText(privatePath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(publicPath, rsa.ExportSubjectPublicKeyInfoPem());
            logger?.LogWarning("Development only: generated a service-token key pair in {Directory}. It is git-ignored and must never be committed.", directory);
        }

        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ServiceAuth:PrivateKeyPath"] = privatePath });
        return privatePath;
    }

    /// <summary>Finds the default dev key directory: scripts/.logs/service-keys under the repository root.</summary>
    /// <returns>The directory path.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk up from the application base directory, then the current directory, looking for the solution file.
    /// 2. Found: use scripts/.logs/service-keys beside it (git-ignored).
    /// 3. Not found: throw, asking for ServiceAuth:DevKeyDirectory, rather than writing a key somewhere unexpected.
    /// </remarks>
    private static string DefaultDevKeyDirectory()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "AgentOrchestrationPlatform.sln")))
                {
                    return Path.Combine(dir.FullName, "scripts", ".logs", "service-keys");
                }

                dir = dir.Parent;
            }
        }

        throw new InvalidOperationException("Could not find the repository root to place the Development service key; set ServiceAuth:DevKeyDirectory.");
    }
}
