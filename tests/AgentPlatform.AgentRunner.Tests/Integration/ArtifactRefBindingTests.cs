// File: ArtifactRefBindingTests.cs
// The artifactRef input binding at run time (build-connector-framework D9; control C44), over the real implementations: a real agent.invoke execution
// whose TaskInput is {"artifactRef":"<id>"} receives the D7 summary ONLY (columns, rowCount, sample): the bytes the stub provider received hold the
// sample but no record beyond it, and the node's own output never holds the full content; an artifact of another run, another project or another
// tenant, an expired one and a random id all fail the node with one fixed Validation message and nothing is sent to the model. The node type descriptors
// and the Registry's accepting set agree.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

using System.Security.Cryptography;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.NodeTypes;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>artifactRef on agent.invoke, and the descriptor flag.</summary>
public sealed class ArtifactRefBindingTests
{
    /// <summary>C44: the node types whose descriptors accept an artifactRef are exactly the Registry's accepting set (so draft validation and promotion agree with the Runner).</summary>
    [Fact]
    public void Descriptors_AndTheRegistryRule_AgreeOnWhoAcceptsAnArtifactRef()
    {
        var accepting = NodeTypeDescriptorCatalog.All().Where(d => d.AcceptsArtifactRef).Select(d => d.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(ArtifactBindingRule.AcceptingNodeTypes.OrderBy(k => k, StringComparer.Ordinal).ToArray(), accepting);
        Assert.Contains("agent.invoke", accepting);
        Assert.DoesNotContain("toolkit.http", accepting);
    }

    private static async Task<(DefinitionRig Rig, StubProviderServer Stub, Guid ArtifactId, Guid AgentId, Guid VersionId)> BuildAsync()
    {
        var stub = await StubProviderServer.StartAsync((_, _) => (200, "{\"content\":[{\"type\":\"text\",\"text\":\"Summarised.\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":70,\"output_tokens\":9}}"));
        var rig = await CreateAsync(
            (c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", Items(800, "RECORD-50-MARK", 50)), // first record beyond the 50-record sample
            configure: new Dictionary<string, string?>
            {
                ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                ["LlmGateway:Anthropic:BaseAddress"] = stub.BaseAddress.ToString(),
                ["LlmRouting:ModelAliases:standard:0:ProviderId"] = "anthropic",
                ["LlmRouting:ModelAliases:standard:0:ModelId"] = "claude-sonnet-5-5",
            });
        await using (var scope = rig.Provider.CreateAsyncScope())
        {
            var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(rig.World.TenantId, null), "anthropic", "sk-test-ref-default-0123456789", rig.World.Author.UserId, default);
            await keys.SetAsync(new ProviderKeyScope(rig.World.TenantId, rig.ProjectId), "anthropic", "sk-test-ref-project-0123456789", rig.World.Author.UserId, default);
        }

        var artifactId = JsonDocument.Parse((await rig.CallAsync()).ResultJson!).RootElement.GetProperty("artifactId").GetGuid();
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "Summarise the data you are given.", "standard", 5, 16000, Array.Empty<Guid>());
        return (rig, stub, artifactId, agentId, versionId);
    }

    /// <summary>C44: the agent receives the summary (rowCount 800, a sample of 50), never a record beyond the sample, and the node output holds no full content.</summary>
    [Fact]
    public async Task AgentInvoke_ReceivesTheSummaryOnly()
    {
        var (rig, stub, artifactId, agentId, versionId) = await BuildAsync();
        await using var _ = rig;
        await using var __ = stub;
        var executor = rig.Provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();

        var result = await executor.ExecuteAsync(Context(rig.RunId, rig.World.TenantId, agentId, versionId, "{\"artifactRef\":\"" + artifactId + "\"}"), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var body = Assert.Single(stub.Requests).Body;
        Assert.Contains("rowCount", body, StringComparison.Ordinal);
        Assert.Contains("\\u0022sample\\u0022", body.Replace("\\\"", "\\u0022"), StringComparison.Ordinal);
        Assert.Contains(artifactId.ToString(), body, StringComparison.Ordinal);
        Assert.DoesNotContain("RECORD-50-MARK", body, StringComparison.Ordinal);
        Assert.DoesNotContain("RECORD-50-MARK", result.OutputPayloadJson!, StringComparison.Ordinal);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(result.OutputPayloadJson!) < 8 * 1024);

        // Q4: parse what the model received: exactly 50 sample records (ids 0 to 49), rowCount 800, and the artifact id; the marker record (id 50) is not among them.
        var summaryText = System.Text.RegularExpressions.Regex.Match(UserMessageText(body), "\\{\"columns\".*\\}", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        var summary = JsonDocument.Parse(summaryText).RootElement;
        Assert.Equal(800, summary.GetProperty("rowCount").GetInt32());
        Assert.Equal(50, summary.GetProperty("sample").GetArrayLength());
        Assert.Equal(49, summary.GetProperty("sample")[49].GetProperty("id").GetInt32());
        Assert.Equal(artifactId, summary.GetProperty("artifactId").GetGuid());
    }

    /// <summary>The text of the first message of an Anthropic request body: a string, or (the last message is sent as a cached text block) the first block's text.</summary>
    private static string UserMessageText(string body)
    {
        var content = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("messages")[0].GetProperty("content");
        return content.ValueKind == System.Text.Json.JsonValueKind.Array ? content[0].GetProperty("text").GetString()! : content.ToString();
    }

    /// <summary>C42, C44: another run's artifact in the same project, another project's in the same tenant, another tenant's, an expired one, a Pending one and a random id each fail the node with the same fixed message, and the model is never called; the run's own artifact still works (positive control).</summary>
    [Fact]
    public async Task AgentInvoke_RefusesAnArtifactThatIsNotThisRuns()
    {
        var (rig, stub, artifactId, agentId, versionId) = await BuildAsync();
        await using var _ = rig;
        await using var __ = stub;
        var executor = rig.Provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();
        var writer = rig.Provider.GetRequiredService<IArtifactWriter>();
        var document = System.Text.Encoding.UTF8.GetBytes("{\"columns\":[],\"records\":[{\"v\":1}],\"truncated\":false}");
        var (_, otherRun) = await SeedRunAsync(rig.World, rig.ProjectId);
        var sameProjectOtherRun = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, rig.ProjectId, otherRun, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        var foreign = await CreateWorldAsync();
        var (foreignProject, foreignRun) = await SeedRunAsync(foreign, null);
        var foreignArtifact = (await writer.WriteAsync(new ArtifactWriteRequest(foreign.TenantId, foreignProject, foreignRun, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        var expired = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, rig.ProjectId, rig.RunId, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        await ExecAsync("UPDATE artifacts.Artifacts SET ExpiresAt = CreatedAt WHERE ArtifactId = @A;", ("@A", expired));

        var (otherProject, otherProjectRun) = await SeedRunAsync(rig.World, null);
        var sameTenantOtherProject = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, otherProject, otherProjectRun, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        var pending = Guid.NewGuid();
        await rig.Provider.GetRequiredService<IArtifactMetadataStore>().InsertPendingAsync(
            new NewArtifactRow(pending, rig.World.TenantId, rig.ProjectId, rig.RunId, Guid.NewGuid(), null, 10, 1, DateTime.UtcNow.AddDays(1)), default);

        var messages = new List<string?>();
        foreach (var id in new[] { sameProjectOtherRun, sameTenantOtherProject, foreignArtifact, expired, pending, Guid.NewGuid() })
        {
            var result = await executor.ExecuteAsync(Context(rig.RunId, rig.World.TenantId, agentId, versionId, "{\"artifactRef\":\"" + id + "\"}"), CancellationToken.None);
            Assert.Equal(NodeExecutionStatus.Failed, result.Status);
            Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
            messages.Add(result.ErrorMessage);
        }

        Assert.Equal(6, messages.Count);
        Assert.Single(messages.Distinct());
        Assert.Empty(stub.Requests);

        var own = await executor.ExecuteAsync(Context(rig.RunId, rig.World.TenantId, agentId, versionId, "{\"artifactRef\":\"" + artifactId + "\"}"), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, own.Status);
        Assert.Single(stub.Requests);
    }
}
