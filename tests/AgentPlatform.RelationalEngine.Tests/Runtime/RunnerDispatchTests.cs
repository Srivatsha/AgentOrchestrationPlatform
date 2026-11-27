// File: RunnerDispatchTests.cs
// The shared-file dispatch, exercised for real: ConnectorOperationRule.HasRuntime / IsRelational (the added clause), DefinitionToolRuntime's relational
// dispatch (a "Relational" tool, and a definition-backed HttpApi tool whose pinned version is Relational) and PinnedToolBinding's two dispatch edits, all
// ending in the REAL RelationalToolRuntime over the scripted provider. Tenant and run come from the run context; ids come from the pinned tool version.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Runtime;

/// <summary>HasRuntime and the Runner dispatch for relational tools.</summary>
public sealed class RunnerDispatchTests
{
    /// <summary>The added HasRuntime clause is true for exactly the three Relational operations (ordinal, untrimmed) and leaves the existing pairs alone.</summary>
    [Theory]
    [InlineData("Relational", "query", true)]
    [InlineData("Relational", "read_table", true)]
    [InlineData("Relational", "describe_schema", true)]
    [InlineData("Relational", "request", false)]
    [InlineData("Relational", "Query", false)]
    [InlineData("Relational", " query ", false)]
    [InlineData("relational", "query", false)]
    [InlineData("Relational", null, false)]
    [InlineData("HttpApi", "query", false)]
    [InlineData("HttpApi", "request", true)]
    [InlineData("HttpApi", "definition", true)]
    [InlineData("Documents", "read_document", true)]
    [InlineData("Documents", "query", false)]
    public void HasRuntimeClause(string connectorType, string? key, bool expected)
    {
        Assert.Equal(expected, ConnectorOperationRule.HasRuntime(connectorType, ConnectorOperationRule.EffectiveOperationKey(connectorType, key)));
        Assert.Equal(connectorType == "Relational" && key is "query" or "read_table" or "describe_schema", ConnectorOperationRule.IsRelational(connectorType, key));
    }

    /// <summary>A Relational operation is neither the legacy request nor the definition entry, and has no default operation key.</summary>
    [Fact]
    public void RelationalIsNotTheLegacyPathsAndHasNoDefaultKey()
    {
        Assert.False(ConnectorOperationRule.IsLegacyRequest("Relational", "query"));
        Assert.False(ConnectorOperationRule.IsDefinition("Relational", "query"));
        Assert.Null(ConnectorOperationRule.DefaultOperationKey("Relational"));
        Assert.Null(ConnectorOperationRule.EffectiveOperationKey("Relational", null));
        Assert.False(ConnectorOperationRule.HasRuntime("Relational", ConnectorOperationRule.EffectiveOperationKey("Relational", null)));
    }

    private static ToolVersionDefinition Tool(EngineRig rig, string connectorType, string? operationKey, string pinKey = "get_po", bool pinned = true, bool catalogAvailable = true) => new(
        rig.ToolVersionId, Guid.NewGuid(), null, "lookup_po", "Looks up a PO", 1, DefinitionStatus.Published, connectorType, "{}", "{\"type\":\"object\"}", ToolSideEffect.ReadOnly, null, null,
        Guid.NewGuid(), null, DateTime.UtcNow, null, "AAAA", false, operationKey, catalogAvailable ? "Available" : null, catalogAvailable,
        pinned ? rig.DefinitionVersionId : null, pinned ? rig.ConnectionId : null, pinned ? pinKey : null, null, null, null, false);

    private static DefinitionToolRuntime Runtime(EngineRig rig, bool withRelational = true) => new(
        rig.Definitions, rig.Connections, new ConnectorManifestValidator(), null!, null!, rig.Sink, null!, null!, new AllowAllLinkGate(), NullLogger<DefinitionToolRuntime>.Instance, relational: withRelational ? rig.Runtime : null);

    /// <summary>A tool of connector Relational (operation query) runs through the definition runtime into the engine, with the tenant from the run (R26).</summary>
    [Fact]
    public async Task RelationalToolRunsThroughTheDefinitionRuntime()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(1);

        var outcome = await Runtime(rig).RunAsync(new DefinitionToolCall(rig.TenantA, rig.RunId, "node1", Tool(rig, "Relational", "query"), "{\"po\":\"PO-1\"}"), default);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        Assert.Contains("\"untrusted\":true", outcome.ResultJson, StringComparison.Ordinal);
        Assert.Equal((rig.TenantA, rig.ConnectionId), (rig.Logins.Requests.Single().TenantId, rig.Logins.Requests.Single().ConnectionId));
    }

    /// <summary>A definition-backed HttpApi tool whose pinned version is Relational is dispatched to the engine by the version's engine, with no tool operation key (kind from the manifest).</summary>
    [Fact]
    public async Task DefinitionBackedToolWithARelationalVersionRunsTheEngine()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(1);

        var outcome = await Runtime(rig).RunAsync(new DefinitionToolCall(rig.TenantA, rig.RunId, "node1", Tool(rig, "HttpApi", "definition", "read_pos"), "{}"), default);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        Assert.IsType<AgentPlatform.RelationalEngine.Application.Provider.ReadTableOperation>(rig.Provider.Reads.Single().Operation);
    }

    /// <summary>A host that composes no relational runtime refuses a Relational tool ENGINE_NOT_AVAILABLE and nothing runs (C7).</summary>
    [Fact]
    public async Task HostWithoutTheEngineRefuses()
    {
        var rig = new EngineRig();

        var outcome = await Runtime(rig, withRelational: false).RunAsync(new DefinitionToolCall(rig.TenantA, rig.RunId, "node1", Tool(rig, "Relational", "query"), "{\"po\":\"PO-1\"}"), default);

        Assert.True(outcome.Refused);
        Assert.Equal("ENGINE_NOT_AVAILABLE", outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>A Relational tool without its pin is refused DEFINITION_INVALID before the engine is reached.</summary>
    [Fact]
    public async Task RelationalToolWithoutAPinIsRefused()
    {
        var rig = new EngineRig();

        var outcome = await Runtime(rig).RunAsync(new DefinitionToolCall(rig.TenantA, rig.RunId, "node1", Tool(rig, "Relational", "query", pinned: false), "{\"po\":\"PO-1\"}"), default);

        Assert.Equal("DEFINITION_INVALID", outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
    }

    private static PinnedToolBinding Binding(EngineRig rig, ToolVersionDefinition tool, bool withDefinitionRuntime = true) => new(
        new[] { new PinnedTool(tool) }, "node1", null!, null!, NullLogger.Instance,
        withDefinitionRuntime ? new DefinitionRunContext(rig.TenantA, Runtime(rig), null) : null);

    /// <summary>The tool binding sends a Relational tool down the definition path and returns the engine's result.</summary>
    [Fact]
    public async Task PinnedToolBindingDispatchesARelationalTool()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(1);
        var binding = Binding(rig, Tool(rig, "Relational", "query"));

        var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", "lookup_po", "{\"po\":\"PO-1\"}"), default);

        Assert.True(result.Succeeded, result.ResultJson);
        using var json = JsonDocument.Parse(result.ResultJson);
        Assert.True(json.RootElement.GetProperty("untrusted").GetBoolean());
    }

    /// <summary>A binding built without the definition path refuses a Relational tool DEFINITION_RUNTIME_UNAVAILABLE; nothing runs.</summary>
    [Fact]
    public async Task BindingWithoutTheDefinitionPathRefuses()
    {
        var rig = new EngineRig();
        var binding = Binding(rig, Tool(rig, "Relational", "query"), withDefinitionRuntime: false);

        var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", "lookup_po", "{}"), default);

        Assert.False(result.Succeeded);
        Assert.Contains("DEFINITION_RUNTIME_UNAVAILABLE", result.ResultJson, StringComparison.Ordinal);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>A Relational tool whose catalog row is not Available is refused by the existing availability rule before any dispatch (CONNECTOR_NOT_AVAILABLE).</summary>
    [Fact]
    public async Task UnavailableCatalogRowIsRefusedBeforeDispatch()
    {
        var rig = new EngineRig();
        var binding = Binding(rig, Tool(rig, "Relational", "query", catalogAvailable: false));

        var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", "lookup_po", "{\"po\":\"PO-1\"}"), default);

        Assert.False(result.Succeeded);
        Assert.Contains(ConnectorOperationRule.ConnectorNotAvailableCode, result.ResultJson, StringComparison.Ordinal);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>A Relational tool with no pin columns reaches the binding's pin refusal, not the legacy HTTP path (C25).</summary>
    [Fact]
    public async Task UnpinnedRelationalToolNeverTakesTheLegacyPath()
    {
        var rig = new EngineRig();
        var binding = Binding(rig, Tool(rig, "Relational", "query", pinned: false));

        var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", "lookup_po", "{}"), default);

        Assert.False(result.Succeeded);
        Assert.Contains("DEFINITION_INVALID", result.ResultJson, StringComparison.Ordinal);
    }

    /// <summary>A published approved query with a whole-number input, as a tool pinned to it sees it (project connections part b, D8).</summary>
    private const string VendorManifest = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0",
         "display":{"name":"Lab ERP","description":"Vendors","iconKey":"database"},
         "auth":{"type":"databaseLogin"},
         "operations":[
          {"key":"get_vendor","displayName":"Get vendor","description":"Look up one vendor","kind":"approvedQuery",
           "sql":"SELECT VendorId, Name FROM dbo.Vendors WHERE VendorId = @vendorId",
           "parameters":[{"name":"vendorId","type":"integer","required":true}],
           "columns":[{"name":"VendorId","type":"int"},{"name":"Name","type":"nvarchar"}]}
         ]}
        """;

    /// <summary>D8 run time: a tool over an approved query, run through the pinned tool binding (the path tool.run uses) with the text "1042" (what a For Each row from a file gives), binds an integer parameter as the typed value 1042 and returns rows.</summary>
    [Fact]
    public async Task TextWholeNumberInput_BindsAnIntegerParameter_AndReturnsRows()
    {
        var rig = new EngineRig(manifest: VendorManifest);
        rig.Provider.OnRead = _ => EngineRig.Rows(2);
        var binding = Binding(rig, Tool(rig, "Relational", "query", "get_vendor"));

        var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", "lookup_po", "{\"vendorId\":\"1042\"}"), default);

        Assert.True(result.Succeeded, result.ResultJson);
        var bound = Assert.IsType<AgentPlatform.RelationalEngine.Application.Provider.ApprovedQueryOperation>(rig.Provider.Reads.Single().Operation);
        var parameter = Assert.Single(bound.Parameters);
        Assert.Equal((AgentPlatform.RelationalEngine.Application.Provider.RelationalValueType.Int64, 1042L), (parameter.Type, (long)parameter.Value!));
        using var json = JsonDocument.Parse(result.ResultJson);
        Assert.Equal(2, json.RootElement.GetProperty("rowCount").GetInt32());
    }

    /// <summary>SE-B12 at run time: the names the validator found travel with the approved query to the provider, which resolves and refuses a non-table, non-view before running.</summary>
    [Fact]
    public async Task ApprovedQueryRun_PassesTheReadsFromNamesToTheProvider()
    {
        var rig = new EngineRig(manifest: VendorManifest);
        rig.Validator.ReadsFrom = new[] { "dbo.Vendors" };
        rig.Provider.OnRead = _ => EngineRig.Rows(1);
        var binding = Binding(rig, Tool(rig, "Relational", "query", "get_vendor"));

        var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", "lookup_po", "{\"vendorId\":1042}"), default);

        Assert.True(result.Succeeded, result.ResultJson);
        var bound = Assert.IsType<AgentPlatform.RelationalEngine.Application.Provider.ApprovedQueryOperation>(rig.Provider.Reads.Single().Operation);
        Assert.Equal(new[] { "dbo.Vendors" }, bound.ReadsFrom!.ToArray());
    }

    /// <summary>D8 run time: "abc" for the whole-number input fails with the plain message naming the input and never the value, as a Refused result (nothing was sent): ToolRunNodeExecutor maps a Refused result to the Validation category, which is never retried (its MapFailure; proven for refusals by ToolRunNodeTests).</summary>
    [Fact]
    public async Task NonNumericTextInput_FailsWithThePlainMessage_AsARefusal_NotSentAndNotRetried()
    {
        var rig = new EngineRig(manifest: VendorManifest);
        var binding = Binding(rig, Tool(rig, "Relational", "query", "get_vendor"));

        var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", "lookup_po", "{\"vendorId\":\"abc\"}"), default);

        Assert.False(result.Succeeded);
        Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
        using var json = JsonDocument.Parse(result.ResultJson);
        Assert.Equal("invalid_arguments", json.RootElement.GetProperty("error").GetString());
        Assert.Equal("Input vendorId must be a whole number.", json.RootElement.GetProperty("message").GetString());
        Assert.DoesNotContain("abc", result.ResultJson, StringComparison.Ordinal);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Empty(rig.Logins.Requests);
    }
}
