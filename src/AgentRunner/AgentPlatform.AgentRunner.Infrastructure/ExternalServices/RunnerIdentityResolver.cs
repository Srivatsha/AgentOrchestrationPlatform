// File: RunnerIdentityResolver.cs
// Decides this Runner's identity at start-up (build-run-origin). The Runner ID is, in order: configuration AgentRunner:RunnerId, else a
// value generated once and persisted in a file under the Runner's data folder (never inside the repository), so it survives restarts.
// The data folder is AgentRunner:DataFolder, else <LocalApplicationData>/AgentPlatform/Runner. Two Runner processes on one machine share
// that file, so a second one needs its own AgentRunner:RunnerId (or DataFolder). The machine name and OS account are read from the
// process environment. Nothing here is a secret.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Text.RegularExpressions;

using AgentPlatform.AgentRunner.Application.Models;

using Microsoft.Extensions.Configuration;

/// <summary>Resolves the <see cref="RunnerIdentity"/> of this process.</summary>
public static partial class RunnerIdentityResolver
{
    /// <summary>The configuration key of the explicit Runner ID.</summary>
    public const string RunnerIdKey = "AgentRunner:RunnerId";

    /// <summary>The configuration key of the data folder override.</summary>
    public const string DataFolderKey = "AgentRunner:DataFolder";

    /// <summary>The file inside the data folder that persists a generated Runner ID.</summary>
    public const string RunnerIdFileName = "runner-id.txt";

    /// <summary>Letters, digits, dot, underscore and hyphen, 1 to 64 characters.</summary>
    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex ValidId();

    /// <summary>Resolves the identity from configuration and the process environment.</summary>
    /// <param name="configuration">The Runner configuration.</param>
    /// <returns>The identity.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Pick the data folder (configured, else the per-user application data folder).
    /// 2. Resolve the Runner ID with <see cref="ResolveRunnerId"/>.
    /// 3. Read the machine name and the OS account from the environment.
    /// </remarks>
    public static RunnerIdentity Resolve(IConfiguration configuration)
    {
        var folder = configuration[DataFolderKey];
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentPlatform", "Runner");
        }

        var runnerId = ResolveRunnerId(configuration[RunnerIdKey], folder);
        var account = string.IsNullOrEmpty(Environment.UserDomainName) ? Environment.UserName : Environment.UserDomainName + "\\" + Environment.UserName;
        return new RunnerIdentity(runnerId, Environment.MachineName, account);
    }

    /// <summary>Resolves the Runner ID: configured, else persisted, else generated and persisted.</summary>
    /// <param name="configuredId">The AgentRunner:RunnerId value, or null/blank.</param>
    /// <param name="dataFolder">The folder holding the persisted ID file.</param>
    /// <returns>The Runner ID.</returns>
    /// <exception cref="InvalidOperationException">The configured ID is not 1 to 64 letters, digits, dots, underscores or hyphens.</exception>
    /// <remarks>
    /// Steps:
    /// 1. A configured ID wins (validated; it is never written to the file).
    /// 2. Otherwise reuse the ID in the file when it is valid.
    /// 3. Otherwise generate "runner-" plus 12 hex characters and write the file create-new first, so two processes starting at once agree on one value.
    /// </remarks>
    public static string ResolveRunnerId(string? configuredId, string dataFolder)
    {
        if (!string.IsNullOrWhiteSpace(configuredId))
        {
            var trimmed = configuredId.Trim();
            if (!ValidId().IsMatch(trimmed))
            {
                throw new InvalidOperationException($"{RunnerIdKey} must be 1 to 64 letters, digits, dots, underscores or hyphens.");
            }

            return trimmed;
        }

        var path = Path.Combine(dataFolder, RunnerIdFileName);
        if (TryReadValid(path, out var existing))
        {
            return existing;
        }

        Directory.CreateDirectory(dataFolder);
        var generated = "runner-" + Guid.NewGuid().ToString("N")[..12];
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream);
            writer.Write(generated);
            return generated;
        }
        catch (IOException)
        {
            // Another process created it first, or an invalid file exists: use the winner's value, else replace the invalid file.
            if (TryReadValid(path, out var winner))
            {
                return winner;
            }

            File.WriteAllText(path, generated);
            return generated;
        }
    }

    /// <summary>Reads the ID file when it exists and holds a valid ID.</summary>
    /// <param name="path">The ID file.</param>
    /// <param name="id">The ID when valid.</param>
    /// <returns>True when a valid ID was read.</returns>
    private static bool TryReadValid(string path, out string id)
    {
        id = string.Empty;
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            var text = File.ReadAllText(path).Trim();
            if (!ValidId().IsMatch(text))
            {
                return false;
            }

            id = text;
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
