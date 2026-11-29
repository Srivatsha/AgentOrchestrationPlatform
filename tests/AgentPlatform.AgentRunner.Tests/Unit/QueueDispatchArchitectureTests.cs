// File: QueueDispatchArchitectureTests.cs
// Architecture tests of queue dispatch (build-queue-dispatch, threat note QD-C02 and amendment QD-A02): the Runner reaches a queue ONLY through the Platform API. A source scan proves
// that no AgentRunner project references QueuesService.Infrastructure (or Application) and that no AgentRunner source names a queues. table; the only reference allowed is the pure
// QueuesService.Domain (the stable codes and shape rules). The matching database backstop (DENY INSERT, UPDATE, DELETE on schema queues for runner_restrictions) is asserted in
// QueueDispatchRoutesHostTests. Also pins that neither queue step is allowed inside a sub-workflow and that QueueId is not bindable.

using System.Text.RegularExpressions;
using AgentPlatform.AgentRunner.Application.Bindings;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Unit;

/// <summary>Boundary rules of queue dispatch on the Runner side.</summary>
public sealed class QueueDispatchArchitectureTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "AgentRunner")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    /// <summary>No AgentRunner project references the Queues service's Application or Infrastructure projects.</summary>
    [Fact]
    public void NoRunnerProject_ReferencesQueuesServiceInfrastructureOrApplication()
    {
        foreach (var project in Directory.EnumerateFiles(Path.Combine(Root(), "src", "AgentRunner"), "*.csproj", SearchOption.AllDirectories))
        {
            // Only real ProjectReference items count (a comment may name the rule).
            var references = Regex.Matches(File.ReadAllText(project), "<ProjectReference\\s+Include=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
            Assert.DoesNotContain(references, r => r.Contains("QueuesService.Infrastructure", StringComparison.Ordinal));
            Assert.DoesNotContain(references, r => r.Contains("QueuesService.Application", StringComparison.Ordinal));
            Assert.DoesNotContain(references, r => r.Contains("QueueConsumer.", StringComparison.Ordinal));
        }
    }

    /// <summary>No AgentRunner source file names a table of the queues schema.</summary>
    [Fact]
    public void NoRunnerSource_NamesAQueuesTable()
    {
        var pattern = new Regex(@"\bqueues\.(WorkQueues|QueueItems|QueueItemRuns)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), "src", "AgentRunner"), "*.cs", SearchOptions()))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                // A comment that explains the rule may name the schema; code may not.
                var code = lines[i].TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("///", StringComparison.Ordinal) || code.StartsWith("*", StringComparison.Ordinal))
                {
                    continue;
                }

                Assert.False(pattern.IsMatch(lines[i]), $"{Path.GetFileName(file)} line {i + 1} names a queues table.");
            }
        }
    }

    private static SearchOption SearchOptions() => SearchOption.AllDirectories;

    /// <summary>Neither queue step may run inside a sub-workflow (they are not in the allow-list), and QueueId is not bindable on either.</summary>
    [Fact]
    public void QueueSteps_AreNotAllowedInSubWorkflows_AndQueueIdIsNotBindable()
    {
        var source = File.ReadAllText(Path.Combine(Root(), "src", "AgentRunner", "AgentPlatform.AgentRunner.Infrastructure", "Orchestration", "WorkflowOrchestration.ControlFlow.cs"));
        var start = source.IndexOf("SubWorkflowAllowedNodeTypes = new", StringComparison.Ordinal);
        Assert.True(start > 0);
        var block = source[start..source.IndexOf("};", start, StringComparison.Ordinal)];
        Assert.DoesNotContain("queue.add_item", block, StringComparison.Ordinal);
        Assert.DoesNotContain("queue.read_items", block, StringComparison.Ordinal);
        Assert.DoesNotContain("QueueId", NodeBindings.BindableKeys("queue.add_item"));
        Assert.DoesNotContain("QueueId", NodeBindings.BindableKeys("queue.read_items"));
    }
}
