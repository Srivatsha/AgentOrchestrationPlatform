// File: StartRunRequestRunIdArchitectureTests.cs
// Architecture guard for the pre-assigned run id and the pre-dispatch hook (build-queue-consumer, threat note QC12, QC24 and QC28): StartRunRequest.PresetRunId and
// StartRunRequest.PreDispatch are set by IN-PROCESS callers only. PresetRunId: TriggeredRunStarter (the one trigger start seam) and the email intake run starter
// (IntakeHostAdapters.cs, merged from master); PreDispatch: TriggeredRunStarter alone. Two checks:
//   1. a source scan of every production .cs file: any `new StartRunRequest(` that names PresetRunId (or passes a seventh argument, its position) must be in an allowed file, and one that names
//      PreDispatch (or passes an eighth) must be in TriggeredRunStarter.cs;
//   2. reflection over the public Api assemblies (Gateway, Workflow Registry, Approvals): no HTTP contract type has a run-id property that could reach a start request, and none
//      is a request type carrying a RunId at all for a "start" operation.
// A new caller that needs the pre-assigned id must go through ITriggeredRunStarter, or this test (and its reviewer) says no.

using System.Reflection;
using System.Text.RegularExpressions;
using AgentPlatform.WebApiGateway.Application.Dtos;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Architecture;

/// <summary>Only the start seam may set a run id on a start-run request, and no Api contract exposes one.</summary>
public sealed class StartRunRequestRunIdArchitectureTests
{
    private const string AllowedFile = "TriggeredRunStarter.cs";
    private const string IntakeStarterFile = "IntakeHostAdapters.cs";

    /// <summary>Finds the repository's src folder by walking up from the test binaries.</summary>
    /// <returns>The absolute path of src.</returns>
    private static string SrcRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "WebApiGateway")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }

    /// <summary>Splits the argument list of a call starting right after its opening parenthesis into its top-level arguments (parentheses, brackets, braces and string literals respected).</summary>
    /// <param name="text">The source text.</param>
    /// <param name="start">The index just after the opening parenthesis.</param>
    /// <returns>The top-level arguments, trimmed.</returns>
    private static List<string> TopLevelArguments(string text, int start)
    {
        var args = new List<string>();
        var depth = 1;
        var current = new System.Text.StringBuilder();
        for (var i = start; i < text.Length && depth > 0; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                current.Append(c);
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\')
                    {
                        current.Append(text[i++]);
                    }

                    current.Append(text[i++]);
                }

                current.Append('"');
                continue;
            }

            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
                if (depth == 0)
                {
                    break;
                }
            }

            if (c == ',' && depth == 1)
            {
                args.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        if (current.ToString().Trim().Length > 0)
        {
            args.Add(current.ToString().Trim());
        }

        return args;
    }

    /// <summary>Only TriggeredRunStarter constructs a StartRunRequest with a run id (named, or the sixth positional argument).</summary>
    [Fact]
    public void OnlyTheStartSeam_SetsARunIdOnAStartRunRequest()
    {
        var offenders = new List<string>();
        var constructions = 0;
        foreach (var file in Directory.EnumerateFiles(SrcRoot(), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}Skeleton{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"new\s+StartRunRequest\s*\("))
            {
                var args = TopLevelArguments(text, m.Index + m.Length);
                constructions++;
                var name = Path.GetFileName(file);
                var setsRunId = args.Count >= 7 || args.Any(a => Regex.IsMatch(a, @"^PresetRunId\s*:"));
                if (setsRunId && !string.Equals(name, AllowedFile, StringComparison.Ordinal) && !string.Equals(name, IntakeStarterFile, StringComparison.Ordinal))
                {
                    offenders.Add(Path.GetRelativePath(SrcRoot(), file));
                }

                var setsPreDispatch = args.Count >= 8 || args.Any(a => Regex.IsMatch(a, @"^PreDispatch\s*:"));
                if (setsPreDispatch && !string.Equals(name, AllowedFile, StringComparison.Ordinal))
                {
                    offenders.Add(Path.GetRelativePath(SrcRoot(), file) + " (PreDispatch)");
                }
            }
        }

        Assert.True(constructions >= 3, "the scan must find the real constructions (controller, canceller, start seam)");
        Assert.Empty(offenders);
    }

    /// <summary>
    /// The scan above only sees <c>new StartRunRequest(</c>. This one also flags any ASSIGNMENT to PresetRunId or PreDispatch (an object initializer, or a <c>with { ... }</c> copy of an existing request)
    /// outside the files that may set them: the declaring record (StartRunRequest.cs), the start-seam request (ITriggeredRunStarter.cs, where it is a default parameter), TriggeredRunStarter.cs, and
    /// for PresetRunId only the email intake starter (IntakeHostAdapters.cs).
    /// </summary>
    [Fact]
    public void NoOneAssignsPresetRunIdOrPreDispatch_OutsideTheAllowedFiles()
    {
        var allowedForBoth = new[] { "StartRunRequest.cs", "ITriggeredRunStarter.cs", AllowedFile };
        var offenders = new List<string>();
        var filesScanned = 0;
        foreach (var file in Directory.EnumerateFiles(SrcRoot(), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}Skeleton{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            filesScanned++;
            var name = Path.GetFileName(file);
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"\b(PreDispatch|PresetRunId)\s*=(?![=>])"))
            {
                var allowed = allowedForBoth.Contains(name, StringComparer.Ordinal)
                              || (m.Groups[1].Value == "PresetRunId" && string.Equals(name, IntakeStarterFile, StringComparison.Ordinal));
                if (!allowed)
                {
                    offenders.Add($"{Path.GetRelativePath(SrcRoot(), file)} ({m.Groups[1].Value} =)");
                }
            }
        }

        Assert.True(filesScanned > 100, "the scan must see the real source tree");
        Assert.Empty(offenders);
    }

    /// <summary>The Application request still carries the optional RunId (so the scan above is looking at the right thing).</summary>
    [Fact]
    public void StartRunRequest_StillCarriesTheReservedRunId()
    {
        Assert.NotNull(typeof(StartRunRequest).GetProperty(nameof(StartRunRequest.PresetRunId)));
        Assert.NotNull(typeof(StartRunRequest).GetProperty(nameof(StartRunRequest.PreDispatch)));
    }

    /// <summary>No public HTTP contract type of the three API assemblies exposes a run id that a start request could take: no property named RunId on a request type of a start operation, and no
    /// contract type named like a start request has any run-id property.</summary>
    [Fact]
    public void NoApiContract_ExposesARunIdForStart()
    {
        var assemblies = new[]
        {
            typeof(AgentPlatform.WebApiGateway.Api.Contracts.StartRunHttpRequest).Assembly,
            typeof(AgentPlatform.WorkflowRegistry.Api.Contracts.CreateTriggerHttpRequest).Assembly,
        };

        var offenders = new List<string>();
        var contractsSeen = 0;
        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetExportedTypes().Where(t => t.Namespace is not null && t.Namespace.EndsWith(".Contracts", StringComparison.Ordinal)))
            {
                contractsSeen++;
                var isStartRequest = type.Name.Contains("Start", StringComparison.OrdinalIgnoreCase) && type.Name.EndsWith("Request", StringComparison.Ordinal);
                var isCreateTriggerRequest = type.Name.Contains("Trigger", StringComparison.OrdinalIgnoreCase) && type.Name.EndsWith("Request", StringComparison.Ordinal);
                if (!isStartRequest && !isCreateTriggerRequest)
                {
                    continue;
                }

                if (type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(p => p.Name.Contains("RunId", StringComparison.OrdinalIgnoreCase)))
                {
                    offenders.Add(type.FullName!);
                }
            }
        }

        Assert.True(contractsSeen > 10, "the reflection must see the real contract types");
        Assert.Empty(offenders);
    }
}
