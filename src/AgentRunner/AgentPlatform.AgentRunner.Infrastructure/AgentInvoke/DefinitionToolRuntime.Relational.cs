// File: DefinitionToolRuntime.Relational.cs
// The Relational dispatch of DefinitionToolRuntime (build-data-engine-relational), kept in its own partial file so the shared runtime changes by a few lines
// only. Two tools reach it: a tool whose connector is "Relational" (operation query, read_table or describe_schema), and a definition-backed HttpApi tool
// whose pinned definition version has engine Relational. Both are handed to IRelationalToolRuntime with ids from the run context and the pinned tool
// version only (the model's arguments are passed through as text and bound by the engine against the published declaration). When this host does not
// compose the engine the call is refused ENGINE_NOT_AVAILABLE and nothing runs.

using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.RelationalEngine.Application.Execution;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

public sealed partial class DefinitionToolRuntime
{
    /// <summary>Gets whether the tool names the Relational connector directly (Relational plus query, read_table or describe_schema).</summary>
    /// <param name="call">The call.</param>
    /// <returns>True for a Relational tool.</returns>
    private static bool IsRelationalTool(DefinitionToolCall call) =>
        ConnectorOperationRule.IsRelational(call.Tool.ConnectorType, call.Tool.EffectiveOperationKey);

    /// <summary>Runs a Relational call through the engine runtime.</summary>
    /// <param name="call">The call; the tenant is the run's.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The mapped outcome: the result, a refusal (nothing was sent to a database) or a failure with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse ENGINE_NOT_AVAILABLE when this host composes no relational runtime, and DEFINITION_INVALID when the pin is incomplete.
    /// 2. Build the call from the run context and the pinned tool version (definition version, connection, operation key, credential pair, caps).
    /// 3. Map the engine outcome onto DefinitionToolOutcome unchanged.
    /// </remarks>
    private async Task<DefinitionToolOutcome> RunRelationalAsync(DefinitionToolCall call, CancellationToken cancellationToken)
    {
        if (_relational is null)
        {
            return DefinitionToolOutcome.Refuse(EngineNotAvailable, "This tool's connector engine is not available on this runner, so nothing was run.");
        }

        var tool = call.Tool;
        if (tool.Pin is not { } pin)
        {
            return DefinitionToolOutcome.Refuse(DefinitionInvalidCode, "This tool's definition pin is incomplete, so nothing was run.");
        }

        var outcome = await _relational.RunAsync(
            new RelationalToolCall(
                call.TenantId, call.RunId, call.NodeId, tool.ToolVersionId, IsRelationalTool(call) ? tool.EffectiveOperationKey : null, pin.DefinitionVersionId, pin.ConnectionId, pin.OperationKey,
                tool.CredentialTargetType, tool.CredentialScopeName, tool.MaxRecordsPerCall, call.ArgumentsJson, call.Capability),
            cancellationToken).ConfigureAwait(false);
        if (IsLinkRefusalCode(outcome.ErrorCode))
        {
            // build-project-connections D4: the Broker's own link denial (a race with the early gate) reached the engine as a login refusal with the link code: the same plain refusal.
            var detail = await _connections.FindAsync(call.TenantId, pin.ConnectionId, cancellationToken).ConfigureAwait(false);
            return await RefuseLinkAsync(call, pin, outcome.ErrorCode!, detail?.Connection.Name, null, cancellationToken).ConfigureAwait(false);
        }

        return new DefinitionToolOutcome(outcome.ResultJson, outcome.ErrorCode, outcome.ErrorMessage, outcome.Refused);
    }
}
