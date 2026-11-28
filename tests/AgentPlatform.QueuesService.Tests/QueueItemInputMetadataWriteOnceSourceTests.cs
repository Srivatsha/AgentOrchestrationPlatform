// File: QueueItemInputMetadataWriteOnceSourceTests.cs
// Source-scanning guard for the write-once rule of queues.QueueItems.InputMetadata (build-queue-dispatch, owner decision of 2026-11-28). There is deliberately no database trigger on that table
// (a trigger breaks UPDATE ... OUTPUT in the claim path of builds without OUTPUT INTO), so the rule lives in code: only INSERT statements may name InputMetadata. This test reads every .cs file
// under src/ and fails when a statement that updates queues.QueueItems has InputMetadata in its SET list, or when ExecuteUpdate sets it.

namespace AgentPlatform.QueuesService.Tests;

using System.Text.RegularExpressions;

using Xunit;

/// <summary>Fails if any source file updates InputMetadata on queues.QueueItems.</summary>
public sealed class QueueItemInputMetadataWriteOnceSourceTests
{
    private static readonly Regex UpdateStatement = new(
        @"UPDATE\s+(?:TOP\s*\([^)]*\)\s*)?(?:queues\.)?\[?QueueItems\]?\s+SET\b(?<set>.*?)(?:\bWHERE\b|\bOUTPUT\b|\bFROM\b|;|""\s*;|$)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex ExecuteUpdateSetsInputMetadata = new(
        @"SetProperty\s*\(\s*\w+\s*=>\s*\w+\.InputMetadata\b",
        RegexOptions.Compiled);

    /// <summary>Finds the repository's src folder by walking up from the test binary.</summary>
    /// <returns>The absolute path of src.</returns>
    private static string SourceRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "QueuesService")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "src");
    }

    /// <summary>No source file updates InputMetadata of queues.QueueItems.</summary>
    /// <remarks>Steps: enumerate .cs files under src (skipping bin and obj); in each, find every UPDATE ... SET statement on QueueItems and check its SET list; also check ExecuteUpdate SetProperty calls on InputMetadata; report file names.</remarks>
    [Fact]
    public void NoStatementUpdatesInputMetadata()
    {
        var offenders = new List<string>();
        var scanned = 0;
        foreach (var file in Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var separator = Path.DirectorySeparatorChar;
            if (file.Contains($"{separator}bin{separator}") || file.Contains($"{separator}obj{separator}"))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            scanned++;
            foreach (Match match in UpdateStatement.Matches(text))
            {
                if (match.Groups["set"].Value.Contains("InputMetadata", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add(file);
                }
            }

            if (ExecuteUpdateSetsInputMetadata.IsMatch(text))
            {
                offenders.Add(file);
            }
        }

        Assert.True(scanned > 100, "The scan found too few source files; the source root is wrong.");
        Assert.True(offenders.Count == 0, "InputMetadata is write-once; these files update it: " + string.Join(", ", offenders.Distinct()));
    }

    /// <summary>The scanner itself recognises a violating statement (so a passing scan means something).</summary>
    /// <remarks>Steps: run the pattern over a sample UPDATE that sets InputMetadata and one that does not.</remarks>
    [Fact]
    public void Scanner_RecognisesAViolatingStatement()
    {
        var bad = UpdateStatement.Match("UPDATE queues.QueueItems SET StatusId = 3, InputMetadata = @M WHERE ItemId = @I;");
        Assert.True(bad.Success && bad.Groups["set"].Value.Contains("InputMetadata", StringComparison.Ordinal));
        var good = UpdateStatement.Match("UPDATE queues.QueueItems SET StatusId = 3 WHERE ItemId = @I AND InputMetadata IS NOT NULL;");
        Assert.True(good.Success && !good.Groups["set"].Value.Contains("InputMetadata", StringComparison.Ordinal));
    }
}
