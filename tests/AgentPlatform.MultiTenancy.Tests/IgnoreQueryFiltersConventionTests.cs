// File: IgnoreQueryFiltersConventionTests.cs
// This chunk's Deliverables call for "IgnoreQueryFilters() usage is grep-able platform-wide
// (this library should make that pattern easy to search for, e.g. by convention or a Roslyn
// analyzer if time allows)." A full Roslyn analyzer was judged out of scope for this chunk's
// time budget; the convention adopted instead - every IgnoreQueryFilters() call site carries a
// "// TENANT-ISOLATION-OVERRIDE:" comment on the same or immediately preceding line, explaining
// why cross-tenant access is intentional there - is enforced here the same way it would be
// enforced in CI: by scanning the actual solution source for the pattern. This test is what
// makes the convention a real, checked gate rather than a README-only aspiration; it should be
// copied into (or referenced from) every consuming service's own test suite as that service
// adds IgnoreQueryFilters() call sites of its own.

using System.Text.RegularExpressions;

using Xunit;

namespace AgentPlatform.MultiTenancy.Tests;

/// <summary>
/// Scans the solution's own C# source for <c>IgnoreQueryFilters()</c> call sites and asserts
/// each one carries the <c>TENANT-ISOLATION-OVERRIDE</c> marker comment convention.
/// </summary>
public sealed class IgnoreQueryFiltersConventionTests
{
    private const string MarkerComment = "TENANT-ISOLATION-OVERRIDE";

    /// <summary>
    /// Every <c>IgnoreQueryFilters()</c> call in the solution's source is preceded (same or
    /// prior line) by a <c>TENANT-ISOLATION-OVERRIDE</c> comment explaining the intentional
    /// cross-tenant access - the convention this library substitutes for a full Roslyn analyzer.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Walk every *.cs file under the repository's src/ and tests/ directories, skipping
    ///    build output (bin/obj).
    /// 2. For each line containing an actual fluent invocation (a dot immediately followed by
    ///    the method name and an opening parenthesis, so prose mentions in comments/doc text -
    ///    like this file's own header, or this test's name - never count as call sites), check
    ///    that line or the one immediately above it contains the marker comment.
    /// 3. Collect every violation and fail with all of them named at once, not just the first.
    /// </remarks>
    [Fact]
    public void EveryIgnoreQueryFiltersCall_CarriesTheOverrideMarkerComment()
    {
        var repositoryRoot = FindRepositoryRoot();
        var violations = new List<string>();
        var callSitePattern = new Regex(@"\.IgnoreQueryFilters\s*\(", RegexOptions.Compiled);

        foreach (var file in EnumerateSourceFiles(repositoryRoot))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!callSitePattern.IsMatch(lines[i]))
                {
                    continue;
                }

                var sameLine = lines[i].Contains(MarkerComment, StringComparison.Ordinal);
                var priorLine = i > 0 && lines[i - 1].Contains(MarkerComment, StringComparison.Ordinal);

                if (!sameLine && !priorLine)
                {
                    violations.Add($"{file}:{i + 1}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "The following IgnoreQueryFilters() call sites are missing a TENANT-ISOLATION-OVERRIDE " +
            $"marker comment on the same or immediately preceding line:{Environment.NewLine}" +
            string.Join(Environment.NewLine, violations));
    }

    /// <summary>
    /// Enumerates every <c>*.cs</c> file under <paramref name="repositoryRoot"/>'s <c>src</c> and
    /// <c>tests</c> directories, excluding build output.
    /// </summary>
    /// <param name="repositoryRoot">The repository root directory.</param>
    /// <returns>Every matching source file's full path.</returns>
    private static IEnumerable<string> EnumerateSourceFiles(string repositoryRoot)
    {
        foreach (var topLevel in new[] { "src", "tests" })
        {
            var directory = Path.Combine(repositoryRoot, topLevel);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                {
                    continue;
                }

                yield return file;
            }
        }
    }

    /// <summary>
    /// Walks upward from the test assembly's output directory to find the repository root,
    /// identified by the presence of the solution file.
    /// </summary>
    /// <returns>The repository root's full path.</returns>
    /// <exception cref="DirectoryNotFoundException">Thrown if no ancestor directory contains the
    /// solution file - this test cannot meaningfully run outside the repository checkout.</exception>
    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (directory.GetFiles("*.sln").Length > 0)
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root (no ancestor directory contains a .sln file).");
    }
}
