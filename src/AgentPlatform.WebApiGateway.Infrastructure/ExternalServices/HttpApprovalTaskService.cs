// File: HttpApprovalTaskService.cs
// The real Gateway IApprovalTaskService (component-technical-specification.md section 22): it
// replaced UnavailableApprovalTaskService, which always failed. It calls the Approvals API over HTTP
// and FORWARDS THE CALLER'S OWN BEARER TOKEN (ICallerBearerToken), so the Approvals service - which
// owns the assignee rules - reads the resolver from the validated token. The Gateway never sends a
// resolver id of its own.
//
// Outbound-call hygiene (the Gateway is the one place a browser reaches this API from): a fixed
// base address from configuration (never from a request), a timeout and a circuit breaker on the typed
// HttpClient (see DI), and no token or body ever written to a log.
//
// Status mapping, matched by ApprovalsController: 409 -> TaskAlreadyResolvedException (a benign "already
// handled"), 403 -> ApprovalNotPermittedException, 404 -> ApprovalTaskNotFoundException; anything else,
// and any transport failure, -> ApprovalsServiceUnavailableException.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>Resolves and lists approval tasks through the Approvals API, as the caller.</summary>
public sealed class HttpApprovalTaskService : IApprovalTaskService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly ICallerBearerToken _callerToken;
    private readonly ILogger<HttpApprovalTaskService> _logger;

    /// <summary>Creates the service over a typed <see cref="HttpClient"/> whose base address is the Approvals API.</summary>
    /// <param name="httpClient">The client.</param>
    /// <param name="callerToken">The current request's bearer token.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public HttpApprovalTaskService(HttpClient httpClient, ICallerBearerToken callerToken, ILogger<HttpApprovalTaskService> logger)
    {
        _httpClient = httpClient;
        _callerToken = callerToken;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. POST the decision and comment to the Approvals API with the caller's token. The resolver is
    ///    not in the body: the Approvals API takes it from the token.
    /// 2. Map 204 to success, 409/403/404 to their domain exceptions, anything else to unavailable.
    /// </remarks>
    public async Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment)
    {
        using var request = NewRequest(HttpMethod.Post, $"/api/v1/approval-tasks/{taskId.Value}/resolve");
        request.Content = JsonContent.Create(new { decision = decision.ToString(), comment }, options: Json);

        using var response = await SendAsync(request, CancellationToken.None).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case HttpStatusCode.NoContent:
            case HttpStatusCode.OK:
                return;
            case HttpStatusCode.Conflict:
                throw new TaskAlreadyResolvedException(taskId.ToString());
            case HttpStatusCode.Forbidden:
                throw new ApprovalNotPermittedException(taskId.ToString());
            case HttpStatusCode.NotFound:
                throw new ApprovalTaskNotFoundException(taskId.ToString());
            default:
                _logger.LogWarning("Approvals API answered {Status} to a resolve of task {TaskId}.", (int)response.StatusCode, taskId);
                throw new ApprovalsServiceUnavailableException();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ListVisibleTaskIdsAsync(ApprovalListState state, int limit, CancellationToken cancellationToken = default)
    {
        var path = state == ApprovalListState.Pending
            ? "/api/v1/approval-tasks/pending"
            : $"/api/v1/approval-tasks/closed?limit={Math.Clamp(limit, 1, 200)}";

        using var request = NewRequest(HttpMethod.Get, path);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Approvals API answered {Status} to a {State} list.", (int)response.StatusCode, state);
            throw new ApprovalsServiceUnavailableException();
        }

        var rows = await response.Content.ReadFromJsonAsync<List<TaskIdWire>>(Json, cancellationToken).ConfigureAwait(false) ?? new List<TaskIdWire>();
        return rows.Select(r => r.ApprovalTaskId).ToList();
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        if (!string.IsNullOrWhiteSpace(_callerToken.Token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _callerToken.Token);
        }

        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        // Polly v7 (the HttpClient policy handlers) and Polly 8 (Polly.Core, referenced elsewhere in this
        // solution) both define these exception names, so they are matched by name rather than by type.
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
            || ex.GetType().Name is "BrokenCircuitException" or "TimeoutRejectedException")
        {
            _logger.LogWarning(ex, "Approvals API call {Method} {Path} failed in transit.", request.Method, request.RequestUri);
            throw new ApprovalsServiceUnavailableException(ex);
        }
    }

    private sealed record TaskIdWire(Guid ApprovalTaskId);
}
