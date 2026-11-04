// File: HttpWorkflowRunTrigger.cs
// The concrete IWorkflowRunTrigger. Starts a run the same way every other caller does: an
// authenticated POST to the Gateway's POST /api/v1/runs (the endpoint that resolves the PROMOTED
// version in the Gateway's served environment, enforces the tenant's run quota and dispatches to
// Durable Task). Before 2026-11-03 this posted to a "/api/v1/runs/from-trigger" route that never
// existed, so no trigger could ever start a run; it now targets the real endpoint.
//
// Authentication: a short-lived token minted by ServiceTokenIssuer, carrying the tenant of the
// workflow that owns the trigger (looked up server-side - see SqlWorkflowTenantLookup). The
// Idempotency-Key header the endpoint requires is a fresh GUID: duplicate-fire suppression already
// happens earlier, in ITriggerFireLedger (a unique-constraint insert keyed on the occurrence),
// so by the time this runs the fire is known to be new.
//
// Exceptions propagate to TriggerSchedulerService, which already wraps this call in its own
// try/catch and logs - this class does not swallow errors, so a genuine failure (for example "no
// version promoted to Dev", which the Gateway answers with 404) is logged at the one place that
// decides how to react.

using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;

/// <summary>HTTP-based <see cref="IWorkflowRunTrigger"/>.</summary>
public sealed class HttpWorkflowRunTrigger : IWorkflowRunTrigger
{
    private readonly HttpClient _httpClient;
    private readonly WorkflowRunTriggerOptions _options;
    private readonly ServiceTokenIssuer _tokenIssuer;
    private readonly IWorkflowTenantLookup _tenantLookup;
    private readonly ILogger<HttpWorkflowRunTrigger> _logger;

    /// <summary>Creates the trigger.</summary>
    /// <param name="httpClient">An <see cref="HttpClient"/>, normally obtained via <see cref="IHttpClientFactory"/>.</param>
    /// <param name="options">The configured run-start endpoint.</param>
    /// <param name="tokenIssuer">Mints the per-fire bearer token.</param>
    /// <param name="tenantLookup">Resolves the workflow's owning tenant.</param>
    /// <param name="logger">Logs each start (A09: security-relevant service-initiated action).</param>
    public HttpWorkflowRunTrigger(
        HttpClient httpClient,
        IOptions<WorkflowRunTriggerOptions> options,
        ServiceTokenIssuer tokenIssuer,
        IWorkflowTenantLookup tenantLookup,
        ILogger<HttpWorkflowRunTrigger> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _tokenIssuer = tokenIssuer;
        _tenantLookup = tenantLookup;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the workflow's owning tenant; a workflow that no longer exists throws.
    /// 2. Mint a token for (trigger, tenant) and POST the workflow id with an empty JSON input.
    ///    The <paramref name="environment"/> argument is informational: the Gateway runs whatever is
    ///    promoted to ITS configured environment and never accepts one per request.
    /// 3. EnsureSuccessStatusCode - a non-2xx response throws to the caller, per the file header.
    /// </remarks>
    public async Task StartRunAsync(WorkflowId workflowId, EnvironmentName environment, TriggerId triggerId, CancellationToken cancellationToken = default)
    {
        var tenantId = await _tenantLookup.GetTenantIdAsync(workflowId.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Workflow {workflowId.Value} no longer exists; trigger {triggerId.Value} cannot start a run.");

        using var request = new HttpRequestMessage(HttpMethod.Post, _options.RunStartEndpoint)
        {
            Content = JsonContent.Create(new { workflowId = workflowId.Value, inputPayloadJson = "{}" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _tokenIssuer.Issue(triggerId.Value, tenantId));
        request.Headers.Add("Idempotency-Key", $"trigger-{triggerId.Value:N}-{Guid.NewGuid():N}");

        var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Trigger {TriggerId} asked the Gateway to start workflow {WorkflowId} for tenant {TenantId}: HTTP {StatusCode}.",
            triggerId.Value, workflowId.Value, tenantId, (int)response.StatusCode);
        response.EnsureSuccessStatusCode();
    }
}
