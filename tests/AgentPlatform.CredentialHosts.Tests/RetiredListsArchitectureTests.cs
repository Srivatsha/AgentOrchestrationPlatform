// File: RetiredListsArchitectureTests.cs
// QA-D08 (build-destination-simplification, revision cycle 1): the retired allowed-hosts design stays retired. Scans every C# and JSON file under src (bin, obj and the DataModel migration
// scripts excluded; comment lines skipped) and fails on:
//   * the deprecated tables security.CredentialScopeAllowedHosts / CredentialScopeHostBindings (migration 0053 leaves them in place, unread);
//   * the retired permission credentials.hosts.manage and the /allowed-hosts routes;
//   * any configuration key "<Section>:AllowedHosts", ":AllowedServers" or ":AllowedPorts" outside the retired-key arrays that only log once that the key is no longer used.

using System.Text.RegularExpressions;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>No code reads the retired lists.</summary>
public sealed class RetiredListsArchitectureTests
{
    private static readonly string[] RetiredTokens = { "CredentialScopeAllowedHosts", "CredentialScopeHostBindings", "credentials.hosts.manage", "/allowed-hosts" };

    private static readonly Regex RetiredConfigurationKey = new("\"[A-Za-z]+:Allowed(Hosts|Servers|Ports)\\b", RegexOptions.Compiled);

    /// <summary>No retired table, permission, route or list configuration key appears in source (outside comments and the log-once retired-key arrays).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Enumerate *.cs and *.json under src, skipping bin, obj and the migration scripts.
    /// 2. Skip comment lines (//, ///, /*, *).
    /// 3. A retired token anywhere is a violation; a retired configuration key is a violation unless the line declares a RetiredKeys array or is the Platform API's log-once loop.
    /// </remarks>
    [Fact]
    public void RetiredListsAreNotReadAnywhere()
    {
        var root = FindRoot();
        var violations = new List<string>();
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                     .Where(f => !IsExcluded(f)))
        {
            scanned++;
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/*", StringComparison.Ordinal) || trimmed.StartsWith('*'))
                {
                    continue;
                }

                if (RetiredTokens.Any(t => line.Contains(t, StringComparison.Ordinal))
                    || (RetiredConfigurationKey.IsMatch(line) && !line.Contains("RetiredKeys", StringComparison.Ordinal) && !line.Contains("GetSection(k).Exists()", StringComparison.Ordinal)))
                {
                    violations.Add($"{Path.GetRelativePath(root, file)}:{lineNumber}: {trimmed}");
                }
            }
        }

        Assert.True(scanned > 500, "control: the scan found the source files");
        Assert.True(violations.Count == 0, "Retired allowed-hosts references remain:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    /// <summary>True for build output and the migration scripts.</summary>
    private static bool IsExcluded(string path)
    {
        var separator = Path.DirectorySeparatorChar;
        return path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase)
            || path.Contains($"AgentPlatform.DataModel.Migrations{separator}Scripts{separator}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Finds the repository root from the test build folder.</summary>
    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}
