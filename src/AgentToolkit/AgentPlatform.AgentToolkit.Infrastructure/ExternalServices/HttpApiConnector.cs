// File: HttpApiConnector.cs
// The one real IToolConnector implementation this pass ships: a generic HTTP/REST API
// connector. ConnectorType = "HttpApi" is deliberately chosen to match the fixed-GUID row
// build-data-model-migrations already seeded into connectors.ConnectorRegistry for other Tier 2
// chunks' FK needs (see this chunk's pre-start ledger note) - registering this connector's
// catalog entry upserts that existing row rather than inserting a duplicate.

using System.Net;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>
/// A generic HTTP/REST API connector. Rides the session's <see cref="HttpConnectionInfo"/> for
/// any base address/authorization material rather than managing its own credentials, validates
/// every target through <see cref="IOutboundUrlAllowlistPolicy"/> before calling it (SSRF
/// defense), and trims its response body through <see cref="IOutputSummarizer"/> before
/// returning — never a raw multi-KB body verbatim.
/// </summary>
public sealed class HttpApiConnector : IToolConnector
{
    /// <summary>The fixed connector type key — matches the pre-seeded connectors.ConnectorRegistry row.</summary>
    public const string TypeKey = "HttpApi";

    /// <summary>The named <see cref="System.Net.Http.HttpClient"/> this connector resolves via <see cref="IHttpClientFactory"/>; its handler (Polly policies + SSRF-safe connect callback) is configured once at DI registration time in <c>AgentToolkitServiceCollectionExtensions</c>.</summary>
    public const string HttpClientName = "AgentToolkit.HttpApiConnector";

    private static readonly JsonSerializerOptions ArgumentsJsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Connection-level and authority-affecting headers a tool-call's arguments must never be
    /// able to set. Found by security-agent review: .NET's HttpClient honors an explicit "Host"
    /// header on the wire even though the TCP connection still goes to the SSRF-validated IP —
    /// a caller-supplied "Host" could reach an internal-only virtual host co-located on shared
    /// infrastructure at that same public IP, bypassing the allowlist's intent without ever
    /// failing the host/IP checks in <see cref="IOutboundUrlAllowlistPolicy"/>. "Authorization"
    /// is denylisted for the same reason this connector never manages its own credentials in the
    /// first place — only the session's own <see cref="HttpConnectionInfo.AuthorizationHeaderValue"/>
    /// may set it. The remaining entries are standard hop-by-hop/framing headers a caller has no
    /// legitimate reason to control directly.
    /// </summary>
    private static readonly HashSet<string> DisallowedCallerHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Authorization", "Proxy-Authorization", "Content-Length", "Transfer-Encoding", "Connection", "Proxy-Connection"
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOutboundUrlAllowlistPolicy _allowlistPolicy;
    private readonly IOutputSummarizer _outputSummarizer;
    private readonly AgentToolkitOptions _options;
    private readonly ILogger<HttpApiConnector> _logger;

    private HttpConnectionInfo? _connectionInfo;
    private bool _isConnected;

    /// <inheritdoc />
    public string ConnectorType => TypeKey;

    /// <summary>Constructs the connector with its collaborators, all resolved from DI.</summary>
    /// <param name="httpClientFactory">Produces the pre-configured, SSRF-safe named HttpClient.</param>
    /// <param name="allowlistPolicy">The SSRF target validation policy.</param>
    /// <param name="outputSummarizer">The shared output-trimming policy.</param>
    /// <param name="options">This component's configuration (output budget, etc).</param>
    /// <param name="logger">Logger — used only for status/host/category, never request or response bodies.</param>
    public HttpApiConnector(
        IHttpClientFactory httpClientFactory,
        IOutboundUrlAllowlistPolicy allowlistPolicy,
        IOutputSummarizer outputSummarizer,
        IOptions<AgentToolkitOptions> options,
        ILogger<HttpApiConnector> logger)
    {
        _httpClientFactory = httpClientFactory;
        _allowlistPolicy = allowlistPolicy;
        _outputSummarizer = outputSummarizer;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject a second connect on an already-connected instance, and reject an inactive
    ///    session outright — this connector never falls back to opening its own connection.
    /// 2. Reject a session whose declared TargetType does not match this connector's own type —
    ///    attaching an HTTP connector to, say, a mainframe session would be a caller bug worth
    ///    surfacing immediately rather than silently limping along with a null connection info.
    /// 3. Read the session's <c>HttpConnectionInfo</c> payload (base address / authorization
    ///    header, if any were checked out by Runtime) — a session with no such payload is still
    ///    valid (some targets need no authorization header at all), so this defaults to an empty
    ///    payload rather than failing.
    /// </remarks>
    public Task ConnectAsync(ISessionHandle session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (_isConnected)
        {
            throw new ConnectorAlreadyConnectedException(ConnectorType);
        }

        if (!session.IsActive)
        {
            throw new SessionNotUsableException($"Session for run {session.RunId} is not active; refusing to connect.");
        }

        if (!string.Equals(session.TargetType, ConnectorType, StringComparison.Ordinal))
        {
            throw new SessionNotUsableException(
                $"Session target type '{session.TargetType}' does not match this connector's type '{ConnectorType}'.");
        }

        _connectionInfo = session.GetConnection<HttpConnectionInfo>() ?? new HttpConnectionInfo(BaseAddress: null, AuthorizationHeaderValue: null);
        _isConnected = true;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Deserialize <c>request.ArgumentsJson</c> into <see cref="HttpApiInvocationArguments"/>
    ///    — a malformed payload is classified TargetRejected (retrying the identical malformed
    ///    request can never succeed), never left to throw uncategorized.
    /// 2. Resolve the target URL (absolute as authored, or combined against the session's base
    ///    address) and validate it through <see cref="IOutboundUrlAllowlistPolicy"/> — the SSRF
    ///    check runs before any request is built, so a rejected target never causes a socket to
    ///    open at all.
    /// 3. Build the request: attach the session's authorization header (if any) plus any
    ///    caller-supplied headers — except connection-level/authority headers named in
    ///    <see cref="DisallowedCallerHeaderNames"/> (Host, Authorization, etc.), which are
    ///    dropped rather than honored, since an explicit Host header can otherwise reach an
    ///    internal virtual host co-located on an allowlisted target's own IP — and the body if present.
    /// 4. Send via the named, Polly-wrapped, SSRF-safe HttpClient; classify any transport-level
    ///    failure (timeout vs. transient) into <see cref="ConnectorErrorCategory"/>.
    /// 5. Read the response body, trim it via <see cref="IOutputSummarizer"/>, classify a
    ///    non-success status code (5xx/408/429 as Transient/Timeout, everything else as
    ///    TargetRejected), and return a structured, already-trimmed result — the raw body is
    ///    never logged, only its status code and truncation outcome.
    /// </remarks>
    public async Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_isConnected)
        {
            throw new ConnectorNotConnectedException(ConnectorType);
        }

        HttpApiInvocationArguments arguments;
        try
        {
            arguments = JsonSerializer.Deserialize<HttpApiInvocationArguments>(request.ArgumentsJson, ArgumentsJsonOptions)
                        ?? throw new JsonException("Arguments deserialized to null.");
        }
        catch (JsonException ex)
        {
            return ToolInvocationResult.Failure(ConnectorErrorCategory.TargetRejected, $"Invalid tool arguments: {ex.Message}");
        }

        Uri targetUri;
        try
        {
            targetUri = ResolveTargetUri(arguments.Url);
        }
        catch (UriFormatException ex)
        {
            return ToolInvocationResult.Failure(ConnectorErrorCategory.TargetRejected, ex.Message);
        }

        try
        {
            await _allowlistPolicy.ValidateUrlAsync(targetUri, ct).ConfigureAwait(false);
        }
        catch (UnauthorizedTargetException ex)
        {
            return ToolInvocationResult.Failure(ConnectorErrorCategory.TargetRejected, ex.Message);
        }

        using var httpRequest = new HttpRequestMessage(new HttpMethod(arguments.Method), targetUri);
        if (!string.IsNullOrEmpty(_connectionInfo?.AuthorizationHeaderValue))
        {
            httpRequest.Headers.TryAddWithoutValidation("Authorization", _connectionInfo!.AuthorizationHeaderValue);
        }
        if (arguments.Headers is not null)
        {
            foreach (var header in arguments.Headers)
            {
                if (DisallowedCallerHeaderNames.Contains(header.Key))
                {
                    _logger.LogWarning(
                        "Ignored disallowed caller-supplied header {HeaderName} on a request to {Host} - connection-level/authority headers cannot be overridden by tool call arguments.",
                        header.Key, targetUri.Host);
                    continue;
                }
                httpRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }
        if (arguments.Body is not null)
        {
            httpRequest.Content = new StringContent(arguments.Body);
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(httpRequest, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("HTTP call to {Host} timed out.", targetUri.Host);
            return ToolInvocationResult.Failure(ConnectorErrorCategory.Timeout, $"Request to '{targetUri.Host}' timed out.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "HTTP call to {Host} failed transiently.", targetUri.Host);
            return ToolInvocationResult.Failure(ConnectorErrorCategory.Transient, $"Request to '{targetUri.Host}' failed: {ex.Message}");
        }

        var rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var summary = _outputSummarizer.Summarize(rawBody, _options.MaxOutputCharacters);
        var outputJson = JsonSerializer.Serialize(new { statusCode = (int)response.StatusCode, body = summary.Content });

        _logger.LogInformation(
            "HTTP {Method} to {Host} returned {StatusCode} (truncated={Truncated}).",
            arguments.Method, targetUri.Host, (int)response.StatusCode, summary.WasTruncated);

        if (!response.IsSuccessStatusCode)
        {
            var category = ClassifyStatusCode(response.StatusCode);
            return new ToolInvocationResult
            {
                Success = false,
                OutputJson = outputJson,
                WasTruncated = summary.WasTruncated,
                ErrorCategory = category,
                ErrorMessage = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}"
            };
        }

        return ToolInvocationResult.Ok(outputJson, summary.WasTruncated);
    }

    /// <inheritdoc />
    public Task DisconnectAsync()
    {
        _isConnected = false;
        _connectionInfo = null;
        return Task.CompletedTask;
    }

    /// <summary>Resolves the invocation's target URL, combining against the session's base address when the authored URL is relative.</summary>
    /// <param name="url">The URL as authored on the node — absolute, or relative to the session's base address.</param>
    /// <returns>The resolved absolute <see cref="Uri"/>.</returns>
    /// <exception cref="UriFormatException">Thrown when <paramref name="url"/> is relative and no session base address is available to resolve it against, or the result is not a well-formed absolute URI.</exception>
    private Uri ResolveTargetUri(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute))
        {
            return absolute;
        }

        if (_connectionInfo?.BaseAddress is not null && Uri.TryCreate(_connectionInfo.BaseAddress, url, out var combined))
        {
            return combined;
        }

        // Names no part of the URL: this text reaches engine history and the run timeline, and a
        // bound URL can carry a secret.
        throw new UriFormatException("The configured URL is not absolute, and no session base address is configured to resolve it against.");
    }

    /// <summary>Classifies a non-success HTTP status code into a <see cref="ConnectorErrorCategory"/>.</summary>
    /// <param name="statusCode">The response's status code.</param>
    /// <returns>Timeout for 408, Transient for 429/5xx (likely to succeed on retry), TargetRejected for every other 4xx (the request itself is the problem).</returns>
    private static ConnectorErrorCategory ClassifyStatusCode(HttpStatusCode statusCode)
    {
        var code = (int)statusCode;
        if (code == 408)
        {
            return ConnectorErrorCategory.Timeout;
        }
        if (code == 429 || code >= 500)
        {
            return ConnectorErrorCategory.Transient;
        }
        return ConnectorErrorCategory.TargetRejected;
    }
}
