// File: CapabilityCallRuntimeTests.cs
// build-capabilities-17b (revision 1): the chain runtime -> engine -> usage record for a CAPABILITY call, over the REAL RelationalToolRuntime with a scripted provider (no database is touched or
// created): the call's Capability key reaches every RelationalUsageRecord (executed, and refused or failed), a tool call carries none, and a model argument that names a connection or tenant
// is refused as an undeclared key before the pinned connection is used. A live Sql proof needs a customer database, which tests may not create (owner rule), so it does not exist.

using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Runtime;

/// <summary>A capability call through the real runtime: the capability reaches the usage record.</summary>
public sealed class CapabilityCallRuntimeTests
{
    /// <summary>The call a capability action makes: no tool version (Guid.Empty), the capability key, the manifest name as the definition operation.</summary>
    private static RelationalToolCall CapabilityCall(EngineRig rig, string operationKey = "get_po", string arguments = "{\"po\":\"PO-1\"}") =>
        rig.Call(operationKey, arguments, toolOperationKey: RelationalConstants.QueryOperationKey) with { ToolVersionId = Guid.Empty, Capability = "sql" };

    /// <summary>The executed record of a capability call carries the capability key and no tool version; a tool call's record carries none.</summary>
    [Fact]
    public async Task TheCapabilityKey_ReachesTheExecutedUsageRecord_AndAToolCallCarriesNone()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(1);

        var capability = await rig.Runtime.RunAsync(CapabilityCall(rig), default);
        var tool = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(capability.IsOk, capability.ErrorCode);
        Assert.True(tool.IsOk, tool.ErrorCode);
        Assert.Equal(2, rig.Recorder.Records.Count);
        var capabilityRecord = rig.Recorder.Records[0];
        Assert.Equal(("sql", RelationalAuditActions.QueryExecuted), (capabilityRecord.Capability, capabilityRecord.Action));
        Assert.Equal(Guid.Empty, capabilityRecord.ToolVersionId);
        var toolRecord = rig.Recorder.Records[1];
        Assert.Null(toolRecord.Capability);
        Assert.Equal(rig.ToolVersionId, toolRecord.ToolVersionId);
    }

    /// <summary>A refused capability call (an operation that is not in the manifest) is recorded WITH the capability key.</summary>
    [Fact]
    public async Task ARefusedCapabilityCall_IsRecordedWithTheCapabilityKey()
    {
        var rig = new EngineRig();

        var outcome = await rig.Runtime.RunAsync(CapabilityCall(rig, operationKey: "no_such_operation"), default);

        Assert.False(outcome.IsOk);
        var record = Assert.Single(rig.Recorder.Records);
        Assert.Equal("sql", record.Capability);
        Assert.NotEqual("OK", record.Outcome);
    }

    /// <summary>Arguments that name a connection or tenant are undeclared keys: refused, the provider is never reached, and the call keeps its pinned connection.</summary>
    [Fact]
    public async Task AnArgumentThatNamesAConnectionOrTenant_IsRefused_AndTheProviderIsNeverReached()
    {
        var rig = new EngineRig();

        var outcome = await rig.Runtime.RunAsync(CapabilityCall(rig, arguments: $"{{\"po\":\"PO-1\",\"connectionId\":\"{Guid.NewGuid()}\",\"tenantId\":\"{rig.TenantB}\"}}"), default);

        Assert.False(outcome.IsOk);
        Assert.True(outcome.Refused);
        Assert.Empty(rig.Provider.Reads);
    }
}
