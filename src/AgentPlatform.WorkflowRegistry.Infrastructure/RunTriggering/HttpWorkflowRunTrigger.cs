// File: HttpWorkflowRunTrigger.cs
// The concrete IWorkflowRunTrigger - the forward integration point to build-web-api-gateway /
// build-agent-runner-executor, neither of which exists yet in this Tier 2 wave (this chunk's
// briefing: "Tier 2 chunks that depend on another Tier 2 chunk's interface... should code against
// the interface signatures already fixed"). This is a real, working HTTP POST against a
// configurable endpoint - not a silent no-op - so the moment a real endpoint exists at
// WorkflowRunTriggerOptions.RunStartEndpoint, triggers start real runs with no code change here.
// Exceptions are allowed to propagate to TriggerSchedulerService, which already wraps this call
// in its own try/catch (see TriggerSchedulerService.EvaluateAndDispatchAsync's Step 3) - this
// class does not swallow errors itself, so a genuine failure is still visible in logs at the one
// place that decides how to react to it.

using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;

/// <summary>HTTP-based <see cref="IWorkflowRunTrigger"/>.</summary>
public sealed class HttpWorkflowRunTrigger : IWorkflowRunTrigger
{
    private readonly HttpClient _httpClient;
    private readonly WorkflowRunTriggerOptions _options;

    /// <summary>Creates the trigger.</summary>
    /// <param name="httpClient">An <see cref="HttpClient"/>, normally obtained via <see cref="IHttpClientFactory"/>.</param>
    /// <param name="options">The configured run-start endpoint.</param>
    public HttpWorkflowRunTrigger(HttpClient httpClient, IOptions<WorkflowRunTriggerOptions> options)
    {
        _httpClient = httpClient;
        _options = options.Value;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. POST a small JSON body (workflowId, environment, triggerId) to the configured endpoint.
    /// 2. EnsureSuccessStatusCode - a non-2xx response throws, which the caller
    ///    (TriggerSchedulerService) is responsible for catching, per this file's header.
    /// </remarks>
    public async Task StartRunAsync(WorkflowId workflowId, EnvironmentName environment, TriggerId triggerId, CancellationToken cancellationToken = default)
    {
        var response = await _httpClient.PostAsJsonAsync(
            _options.RunStartEndpoint,
            new { workflowId = workflowId.Value, environment = environment.Value, triggerId = triggerId.Value },
            cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();
    }
}
