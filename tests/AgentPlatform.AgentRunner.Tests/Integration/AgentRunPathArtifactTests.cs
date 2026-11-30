// File: AgentRunPathArtifactTests.cs
// The end-to-end proof of the connector framework's run path (build-connector-framework part 2; controls C36, C42, C43 with C25, C31 along the way).
// The REAL AgentInvokeNodeExecutor, Agent Harness, prompt assembler, tool-call parser, pinned tool binding, definition runtime, HTTP engine against a real
// loopback upstream, real artifact writer (encrypted, real SQL rows, real Local store), read_artifact tool, LLM Gateway and real Anthropic adapter run
// against an in-process stub provider that speaks the Anthropic wire format. The scripted model calls the definition-backed tool, reads the artifact id
// out of the tool result it gets back, then pages the artifact with read_artifact three times and answers. From the bytes the stub received the test
// proves: the model's first tool result is a summary (columns, rowCount, sample of 50, artifactId) that does NOT contain a record beyond the sample; the
// read_artifact results carry only the requested pages; and the stored artifact holds all 800 records.

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>A definition-backed tool called by an agent run, with read_artifact paging.</summary>
public sealed class AgentRunPathArtifactTests
{
    private const string ProjectKey = "sk-test-artifact-project-0123456789";
    private const string DefaultKey = "sk-test-artifact-default-0123456789";

    private static (int Status, string Body) ToolUse(string id, string name, string inputJson) =>
        (200, "{\"content\":[{\"type\":\"text\",\"text\":\"Working.\"},{\"type\":\"tool_use\",\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"input\":" + inputJson + "}],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":50,\"output_tokens\":20}}");

    /// <summary>The model sees a summary and an artifact id, pages the artifact within the budget, and never receives a record beyond what it paged.</summary>
    [Fact]
    public async Task LargeResult_ReturnsSummaryPlusArtifact_AndReadArtifactPagesWithinBudget()
    {
        var toolName = string.Empty;
        await using var stub = await StubProviderServer.StartAsync((_, request) =>
        {
            using var document = JsonDocument.Parse(request.Body);
            var results = document.RootElement.GetProperty("messages").EnumerateArray()
                .Where(m => m.GetProperty("content").ValueKind == JsonValueKind.Array)
                .SelectMany(m => m.GetProperty("content").EnumerateArray())
                .Where(b => b.GetProperty("type").GetString() == "tool_result")
                .Select(b => b.GetProperty("content").GetString() ?? string.Empty)
                .ToList();
            if (results.Count == 0)
            {
                return ToolUse("toolu_def", toolName, "{}");
            }

            if (results.Count >= 4)
            {
                return (200, "{\"content\":[{\"type\":\"text\",\"text\":\"Read three pages.\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":70,\"output_tokens\":9}}");
            }

            var artifactId = Regex.Match(results[0], "\"artifactId\":\"([0-9a-f-]{36})\"").Groups[1].Value;
            return ToolUse("toolu_read" + results.Count, "read_artifact", "{\"artifactId\":\"" + artifactId + "\",\"offset\":" + ((results.Count - 1) * 50) + ",\"limit\":50}");
        });
        await using var rig = await CreateAsync(
            (c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Items(800, "RECORD-50-MARK", 50).Replace("\"n700\"", "\"RECORD-700-MARK\"")), // record 50 is the first BEYOND the sample; record 700 is never paged
            configure: new Dictionary<string, string?>
            {
                ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["LlmGateway:Anthropic:BaseAddress"] = stub.BaseAddress.ToString(),
                ["LlmRouting:ModelAliases:standard:0:ProviderId"] = "anthropic",
                ["LlmRouting:ModelAliases:standard:0:ModelId"] = "claude-sonnet-5-5",
            },
            lockSettings: true);
        toolName = rig.ToolName;
        await using (var scope = rig.Provider.CreateAsyncScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(rig.World.TenantId, null), "anthropic", DefaultKey, rig.World.Author.UserId, default);
            await keys.SetAsync(new ProviderKeyScope(rig.World.TenantId, rig.ProjectId), "anthropic", ProjectKey, rig.World.Author.UserId, default);
        }

        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You read data with the tool and page it with read_artifact.", "standard", 12, 16000, new[] { rig.ToolVersionId });
        var executor = rig.Provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();

        var result = await executor.ExecuteAsync(Context(rig.RunId, rig.World.TenantId, agentId, versionId, "List the items."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = JsonDocument.Parse(result.OutputPayloadJson!).RootElement;
        Assert.Equal(4, output.GetProperty("toolCallCount").GetInt32());
        Assert.Equal(0, output.GetProperty("refusedToolCalls").GetInt32());
        Assert.Equal("Read three pages.", output.GetProperty("turnText").GetString());
        Assert.Equal(5, stub.Requests.Count);

        var first = ToolResultsOf(stub.Requests[1].Body);
        var summary = JsonDocument.Parse(Assert.Single(first)).RootElement;
        Assert.Equal(800, summary.GetProperty("rowCount").GetInt32());
        Assert.Equal(50, summary.GetProperty("sample").GetArrayLength());
        Assert.Equal(49, summary.GetProperty("sample")[49].GetProperty("id").GetInt32());
        var artifactId = summary.GetProperty("artifactId").GetGuid();
        // Q4: the marker sits at index 50, the first record beyond the sample. It is absent from the summary request and from the page that holds records 0 to 49,
        // present in the page at offset 50 (the positive control: the artifact does hold it), and never in the node's own output.
        for (var i = 0; i < 3; i++)
        {
            Assert.False(stub.Requests[i].Body.Contains("RECORD-50-MARK", StringComparison.Ordinal), "request " + i + " holds the marker; offsets asked: " + string.Join(";", stub.Requests.Select(r => System.Text.RegularExpressions.Regex.Matches(r.Body, "offset[^,]{1,12}").Count)));
        }

        Assert.Contains("RECORD-50-MARK", stub.Requests[3].Body, StringComparison.Ordinal);
        // The node output holds what the model paged (records 0 to 149 at most) and nothing else: record 700 is in no request and not in the output.
        Assert.All(stub.Requests, request => Assert.DoesNotContain("RECORD-700-MARK", request.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("RECORD-700-MARK", result.OutputPayloadJson, StringComparison.Ordinal);
        // The output grows with the three pages the model chose to read (about 12 KiB for 150 records) but not with the 800-record artifact (over 100 KiB); the
        // under-8-KiB bound for a run that pages nothing is asserted in ArtifactRefBindingTests.
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(result.OutputPayloadJson!) < 32 * 1024, "output bytes: " + System.Text.Encoding.UTF8.GetByteCount(result.OutputPayloadJson!));

        var lastResults = ToolResultsOf(stub.Requests[4].Body);
        Assert.Equal(4, lastResults.Count);
        var delivered = lastResults.Skip(1).Select(r => JsonDocument.Parse(r).RootElement).ToList();
        Assert.Equal(new[] { 0, 50, 100 }, delivered.Select(page => page.GetProperty("offset").GetInt32()).ToArray());
        Assert.Equal(150, delivered.Sum(page => page.GetProperty("returned").GetInt32()));
        Assert.Equal(149, delivered[2].GetProperty("records")[49].GetProperty("id").GetInt32());

        Assert.Equal("Committed", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Equal("800", await ScalarAsync("SELECT RecordCount FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Equal(1, rig.Server.Requests.Count);
        Assert.Single(rig.Sessions.Opens);
        Assert.Equal(rig.World.Scope("invoke"), rig.Sessions.Opens[0].ScopeName);
    }

    /// <summary>Q13: the read_artifact budget is per NODE VISIT (one ExecuteAsync of the agent node): at most 200 records and 256 KiB in all, however many calls the model makes. A model that never stops asking for the next page gets exactly 200 records across its calls, then the fixed ARTIFACT_READ_BUDGET_EXHAUSTED answer; a second ExecuteAsync (a new visit) gets a fresh budget.</summary>
    [Fact]
    public async Task LoopingModel_StaysWithinTheReadBudgetOfOneExecution()
    {
        var toolName = string.Empty;
        var knownArtifactId = string.Empty; // remembered while the first result is still in full: older results are summarised in later prompts
        await using var stub = await StubProviderServer.StartAsync((_, request) =>
        {
            var results = ToolResultsOf(request.Body);
            if (results.Count == 0)
            {
                return ToolUse("toolu_def", toolName, "{}");
            }

            if (results.Count >= 8)
            {
                return (200, "{\"content\":[{\"type\":\"text\",\"text\":\"Enough.\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":70,\"output_tokens\":9}}");
            }

            var match = Regex.Match(results[0], "\"artifactId\":\"([0-9a-f-]{36})\"");
            if (match.Success)
            {
                knownArtifactId = match.Groups[1].Value;
            }

            var artifactId = knownArtifactId;
            return ToolUse("toolu_loop" + results.Count, "read_artifact", "{\"artifactId\":\"" + artifactId + "\",\"offset\":" + ((results.Count - 1) * 50) + ",\"limit\":50}");
        });
        await using var rig = await CreateAsync(
            (c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Items(800)),
            configure: new Dictionary<string, string?>
            {
                ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["LlmGateway:Anthropic:BaseAddress"] = stub.BaseAddress.ToString(),
                ["LlmRouting:ModelAliases:standard:0:ProviderId"] = "anthropic",
                ["LlmRouting:ModelAliases:standard:0:ModelId"] = "claude-sonnet-5-5",
            },
            lockSettings: true);
        toolName = rig.ToolName;
        await using (var scope = rig.Provider.CreateAsyncScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(rig.World.TenantId, null), "anthropic", DefaultKey, rig.World.Author.UserId, default);
            await keys.SetAsync(new ProviderKeyScope(rig.World.TenantId, rig.ProjectId), "anthropic", ProjectKey, rig.World.Author.UserId, default);
        }

        var (agentId, versionId) = await CreateAgentAsync(rig.World, "Keep reading the artifact page by page.", "standard", 12, 64000, new[] { rig.ToolVersionId });
        var executor = rig.Provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();

        var result = await executor.ExecuteAsync(Context(rig.RunId, rig.World.TenantId, agentId, versionId, "Read everything."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        // Older tool results are summarised in later prompts (tool-result windowing), so what the model was DELIVERED is the full text seen when each result first appeared.
        var finalResults = FullToolResultsOf(stub.Requests.Select(r => r.Body));
        var pages = finalResults.Skip(1).ToList();
        var delivered = pages.Where(p => p.Contains("\"records\"", StringComparison.Ordinal)).Select(p => JsonDocument.Parse(p).RootElement.GetProperty("returned").GetInt32()).ToList();
        Assert.Equal(200, delivered.Sum());
        Assert.True(delivered.Count < pages.Count, "later calls were refused");
        Assert.Contains(pages, p => p.Contains("ARTIFACT_READ_BUDGET_EXHAUSTED", StringComparison.Ordinal));

        // A new execution (a new node visit) starts with a fresh budget.
        var requestsBefore = stub.Requests.Count;
        var again = await executor.ExecuteAsync(Context(rig.RunId, rig.World.TenantId, agentId, versionId, "Read everything."), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, again.Status);
        var secondPages = FullToolResultsOf(stub.Requests.Skip(requestsBefore).Select(r => r.Body)).Skip(1).Where(p => p.Contains("\"records\"", StringComparison.Ordinal)).Select(p => JsonDocument.Parse(p).RootElement.GetProperty("returned").GetInt32()).ToList();
        Assert.Equal(200, secondPages.Sum());
        Assert.True(stub.Requests.Count > requestsBefore);
    }

    /// <summary>Every tool result across the given request bodies in order of first appearance, each as its FULL text (the longest copy seen, since windowing replaces older results in later prompts).</summary>
    private static List<string> FullToolResultsOf(IEnumerable<string> bodies)
    {
        var order = new List<string>();
        var full = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var body in bodies)
        {
            using var document = JsonDocument.Parse(body);
            foreach (var block in document.RootElement.GetProperty("messages").EnumerateArray()
                .Where(m => m.GetProperty("content").ValueKind == JsonValueKind.Array)
                .SelectMany(m => m.GetProperty("content").EnumerateArray())
                .Where(b => b.GetProperty("type").GetString() == "tool_result"))
            {
                var id = block.GetProperty("tool_use_id").GetString()!;
                var content = block.GetProperty("content").GetString() ?? string.Empty;
                if (!full.TryGetValue(id, out var seen))
                {
                    order.Add(id);
                    full[id] = content;
                }
                else if (content.Length > seen.Length)
                {
                    full[id] = content;
                }
            }
        }

        return order.Select(id => full[id]).ToList();
    }

    private static List<string> ToolResultsOf(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("content").ValueKind == JsonValueKind.Array)
            .SelectMany(m => m.GetProperty("content").EnumerateArray())
            .Where(b => b.GetProperty("type").GetString() == "tool_result")
            .Select(b => b.GetProperty("content").GetString() ?? string.Empty)
            .ToList();
    }
}
