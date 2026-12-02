// File: DefinitionToolRuntime.Browser.cs
// The Browser dispatch of DefinitionToolRuntime (build-browser-engine), kept in its own partial file so the shared runtime changes by a few lines only. A tool whose connector is
// "BrowserAutomation" and whose operation is one of the 24 that have a runtime is handed to IBrowserToolRuntime with ids from the run context and the pinned tool version only
// (tenant from the validated run context; definition version, connection, operation key, credential pair, fixed parameters and record cap from the pinned tool version). The
// model's arguments are passed through as text and bound by the engine against the operation's declaration (BE-C01, BE-C50). When this host does not compose the engine the
// call is refused ENGINE_NOT_AVAILABLE and nothing runs. This code runs inside the agent.invoke / tool.run activity, never in orchestration code (BE-C54).

using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.BrowserEngine.Application.Execution;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

public sealed partial class DefinitionToolRuntime
{
    /// <summary>Gets whether the tool names the BrowserAutomation connector with one of the 24 operations that have a runtime.</summary>
    /// <param name="tool">The pinned tool version.</param>
    /// <returns>True for a browser tool.</returns>
    public static bool IsBrowserTool(AgentPlatform.AgentCatalog.Application.Models.ToolVersionDefinition tool) =>
        ConnectorOperationRule.IsBrowser(tool.ConnectorType, tool.EffectiveOperationKey);

    /// <summary>Runs a browser call through the engine runtime.</summary>
    /// <param name="call">The call; the tenant is the run's.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The mapped outcome: the result, a refusal (no browser action was performed) or a failure with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse ENGINE_NOT_AVAILABLE when this host composes no browser runtime.
    /// 2. Build the call from the run context and the pinned tool version (the engine refuses a tool that pins no connection).
    /// 3. Map the engine outcome onto DefinitionToolOutcome unchanged, including the engine's own Retryable and PlatformFault flags (the caller never re-derives them from a code string).
    /// </remarks>
    private async Task<DefinitionToolOutcome> RunBrowserAsync(DefinitionToolCall call, CancellationToken cancellationToken)
    {
        if (_browser is null)
        {
            return DefinitionToolOutcome.Refuse(EngineNotAvailable, "This tool's connector engine is not available on this runner, so nothing was run.") with { PlatformFault = true };
        }

        var tool = call.Tool;
        var outcome = await _browser.RunAsync(
            new BrowserToolCall(
                call.TenantId, call.RunId, call.NodeId, tool.ToolVersionId, tool.EffectiveOperationKey ?? string.Empty, tool.ConnectorDefinitionVersionId, tool.ConnectionId,
                tool.CredentialTargetType, tool.CredentialScopeName, tool.FixedParametersJson, call.ArgumentsJson, tool.MaxRecordsPerCall, call.Capability),
            cancellationToken).ConfigureAwait(false);
        if (outcome.ErrorCode == LoginNotInVaultCode && tool.Pin is { } pin)
        {
            // build-project-connections R3-B5: the Broker denied the secure-text lease with LOGIN_NOT_IN_VAULT; the step fails with the plain message (not retried, not shown to the model).
            var detail = _connections is null ? null : await _connections.FindAsync(call.TenantId, pin.ConnectionId, cancellationToken).ConfigureAwait(false);
            return await RefuseLinkAsync(call, pin, LoginNotInVaultCode, detail?.Connection.Name, null, cancellationToken).ConfigureAwait(false);
        }

        return new DefinitionToolOutcome(outcome.ResultJson, outcome.ErrorCode, outcome.ErrorMessage, outcome.Refused, outcome.Retryable, outcome.PlatformFault);
    }
}
