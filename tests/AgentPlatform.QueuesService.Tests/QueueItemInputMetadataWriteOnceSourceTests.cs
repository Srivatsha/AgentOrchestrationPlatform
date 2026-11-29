// File: QueueItemInputMetadataWriteOnceSourceTests.cs
// Source-scanning guards for queues.QueueItems (build-queue-dispatch). The write-once rule of InputMetadata lives in code too (only INSERT statements may name it) and, since migration 0077
// (owner decision 2026-11-29), in the trigger TR_QueueItems_InputMetadataImmutable. These tests read every .cs file under src/ and fail when:
//   - a statement that updates queues.QueueItems has InputMetadata in its SET list, or ExecuteUpdate sets it;
//   - a file that touches queues.QueueItems has an OUTPUT clause without INTO (SQL Server refuses that on a table with an enabled trigger, error 334);
//   - migration 0077 is missing or does not create the trigger.

namespace AgentPlatform.QueuesService.Tests;

using System.Text.RegularExpressions;

using Xunit;

/// <summary>Fails if any source file updates InputMetadata on queues.QueueItems.</summary>
public sealed class QueueItemInputMetadataWriteOnceSourceTests
{
    private static readonly Regex UpdateStatement = new(
        @"UPDATE\s+(?:TOP\s*\([^)]*\)\s*)?(?:queues\.)?\[?QueueItems\]?\s+SET\b(?<set>.*?)(?:\bWHERE\b|\bOUTPUT\b|\bFROM\b|;|""\s*;|$)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex OutputKeyword = new(@"\bOUTPUT\s+(?:inserted|deleted)\.", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

    /// <summary>Every OUTPUT clause in a source file that touches queues.QueueItems writes INTO a table variable (a trigger makes OUTPUT without INTO fail with error 334).</summary>
    /// <remarks>Steps: enumerate .cs files under src that mention QueueItems; drop comment lines; for each OUTPUT keyword take the text up to the next semicolon (at most 900 characters) and require the word INTO in it.</remarks>
    [Fact]
    public void EveryOutputOnQueueItemsFiles_UsesInto()
    {
        var offenders = new List<string>();
        var checkedOutputs = 0;
        foreach (var file in Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var separator = Path.DirectorySeparatorChar;
            if (file.Contains($"{separator}bin{separator}") || file.Contains($"{separator}obj{separator}"))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if (!text.Contains("QueueItems", StringComparison.Ordinal))
            {
                continue;
            }

            var code = string.Join("\n", text.Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            foreach (Match match in OutputKeyword.Matches(code))
            {
                checkedOutputs++;
                var tail = code.Substring(match.Index, Math.Min(900, code.Length - match.Index));
                var semicolon = tail.IndexOf(';', StringComparison.Ordinal);
                var statement = semicolon < 0 ? tail : tail[..semicolon];
                if (!Regex.IsMatch(statement, @"\bINTO\b", RegexOptions.IgnoreCase))
                {
                    offenders.Add(Path.GetFileName(file));
                }
            }
        }

        Assert.True(checkedOutputs >= 3, "The scan found fewer OUTPUT clauses than the three known ones on queues.QueueItems; the pattern or the source root is wrong.");
        Assert.True(offenders.Count == 0, "An OUTPUT clause without INTO breaks UPDATE on a table with a trigger (error 334); fix these files: " + string.Join(", ", offenders.Distinct()));
    }

    /// <summary>Migration 0077 exists and creates the write-once trigger (idempotently) on queues.QueueItems.</summary>
    /// <remarks>Steps: find the script in the migrations project; check the file name and that it holds CREATE OR ALTER TRIGGER queues.TR_QueueItems_InputMetadataImmutable ON queues.QueueItems with AFTER UPDATE and error 51076.</remarks>
    [Fact]
    public void Migration0077_CreatesTheWriteOnceTrigger()
    {
        var scripts = Path.Combine(SourceRoot(), "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema");
        var file = Path.Combine(scripts, "0077_Queues_InputMetadataImmutableTrigger.sql");
        Assert.True(File.Exists(file), "Migration 0077_Queues_InputMetadataImmutableTrigger.sql is missing.");
        var sql = File.ReadAllText(file);
        Assert.Matches(@"CREATE\s+OR\s+ALTER\s+TRIGGER\s+queues\.TR_QueueItems_InputMetadataImmutable\s+ON\s+queues\.QueueItems\s+AFTER\s+UPDATE", sql);
        Assert.Contains("51076", sql, StringComparison.Ordinal);
        Assert.Contains("UPDATE(InputMetadata)", sql, StringComparison.Ordinal);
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
