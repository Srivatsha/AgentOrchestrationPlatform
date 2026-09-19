// File: HttpActionNodeExecutor.cs
// The one real IToolConnector-shaped implementation this chunk requires: an actual
// outbound HTTP call, made from inside a Durable Task Framework activity (never
// from the orchestrator body). This is the node type "http.action" - the
// non-deterministic, side-effecting work the graph interpreter's core loop stays
// completely unaware of the details of.

using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Skeleton.Infrastructure.ExternalServices;

/// <summary>
/// Executes an "http.action" node: issues a real outbound HTTP request to the URL
/// declared in the node's properties and reports success or failure.
/// </summary>
/// <remarks>
/// This plays the role of an <c>IToolConnector</c> from
/// <c>component-technical-specification.md</c> §10, scoped down to the single
/// lifecycle step the walking skeleton needs (invoke). It is idempotent in the
/// sense the checklist requires of a node executor: a GET request has no side
/// effects, so DTF replaying this activity's already-recorded result (rather than
/// re-invoking it) is always safe, and even a genuine re-invocation after a crash
/// before the result was recorded is harmless.
/// </remarks>
public sealed class HttpActionNodeExecutor : INodeExecutor
{
    private const string HttpActionNodeType = "http.action";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<HttpActionNodeExecutor> _logger;

    /// <summary>Creates the executor with the shared HTTP client factory and a logger.</summary>
    /// <param name="httpClientFactory">Used to obtain a pooled <see cref="HttpClient"/> rather than owning one directly.</param>
    /// <param name="logger">Structured logger for this executor's activity.</param>
    public HttpActionNodeExecutor(IHttpClientFactory httpClientFactory, ILogger<HttpActionNodeExecutor> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>Reports whether this executor handles the given node type.</summary>
    /// <param name="nodeType">The node-type discriminator from the graph document.</param>
    /// <returns><c>true</c> only for <c>"http.action"</c>.</returns>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, HttpActionNodeType, StringComparison.Ordinal);

    /// <summary>
    /// Issues the configured HTTP request and reports the outcome.
    /// </summary>
    /// <param name="request">The node to execute; <c>Properties["url"]</c> and <c>Properties["method"]</c> configure the call.</param>
    /// <param name="cancellationToken">Signaled if the host is shutting down mid-call.</param>
    /// <returns>A <see cref="NodeExecutionResult"/> reporting success (2xx) or failure.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the "url" and "method" properties; "method" defaults to GET when absent.
    /// 2. Issue the request through a named HttpClient from the factory (never a
    ///    field-owned HttpClient instance - the factory manages connection pooling
    ///    and DNS refresh correctly, which a long-lived singleton HttpClient does not).
    /// 3. Read a small prefix of the response body for a trimmed output summary -
    ///    per the token-optimization guidance in the Agent Toolkit spec, raw
    ///    multi-KB payloads are never passed back verbatim.
    /// 4. Classify the result: a successful status code (2xx) is NodeOutcome.Succeeded;
    ///    anything else, or any thrown exception, is NodeOutcome.Failed with the
    ///    failure captured in ErrorMessage rather than left to escape uncategorized.
    /// </remarks>
    public async Task<NodeExecutionResult> ExecuteAsync(NodeExecutionRequest request, CancellationToken cancellationToken)
    {
        var url = request.Properties.TryGetValue("url", out var configuredUrl) ? configuredUrl : null;
        var method = request.Properties.TryGetValue("method", out var configuredMethod) ? configuredMethod : "GET";

        if (string.IsNullOrWhiteSpace(url))
        {
            _logger.LogWarning("Node {NodeId} of type {NodeType} has no configured 'url' property.", request.NodeId, request.NodeType);
            return new NodeExecutionResult(request.NodeId, NodeOutcome.Failed, OutputSummary: null, ErrorMessage: "Missing required 'url' property.");
        }

        try
        {
            var client = _httpClientFactory.CreateClient(nameof(HttpActionNodeExecutor));
            using var httpRequest = new HttpRequestMessage(new HttpMethod(method), url);
            using var response = await client.SendAsync(httpRequest, cancellationToken).ConfigureAwait(false);

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var trimmedSummary = body.Length > 200 ? body[..200] + "..." : body;

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Node {NodeId} HTTP call to {Url} succeeded with status {StatusCode}.", request.NodeId, url, (int)response.StatusCode);
                return new NodeExecutionResult(request.NodeId, NodeOutcome.Succeeded, OutputSummary: trimmedSummary, ErrorMessage: null);
            }

            _logger.LogWarning("Node {NodeId} HTTP call to {Url} returned non-success status {StatusCode}.", request.NodeId, url, (int)response.StatusCode);
            return new NodeExecutionResult(request.NodeId, NodeOutcome.Failed, OutputSummary: trimmedSummary, ErrorMessage: $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Node {NodeId} HTTP call to {Url} threw an exception.", request.NodeId, url);
            return new NodeExecutionResult(request.NodeId, NodeOutcome.Failed, OutputSummary: null, ErrorMessage: ex.Message);
        }
    }
}
