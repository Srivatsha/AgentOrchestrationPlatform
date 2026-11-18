// File: ConnectionProbe.cs
// The reachability probe of "test connection" (build-connector-framework D11; controls C21, C28). Runner only. It answers ONE question about a base URL:
// can this platform reach it, under the same egress rules a real call uses? Steps, in order, each with its own generic result code:
//   1. the base URL rules (scheme, port, userinfo, private literal, host allow-list): HOST_NOT_ALLOWED or PRIVATE_ADDRESS;
//   2. DNS and the private-address rule through the shared outbound policy: DNS_FAILED or PRIVATE_ADDRESS;
//   3. ONE unauthenticated GET of the base URL through the definition engine's client (redirects off, no proxy), 10 s timeout, allowed ports only:
//      CONNECT_FAILED, TLS_FAILED, TIMEOUT, REDIRECT_NOT_FOLLOWED (3xx), HTTP_STATUS (any other non-2xx), OK.
// The response is never read beyond a 64 KiB drain and nothing the upstream sent is kept: the result is a code, the HTTP status number and the elapsed
// milliseconds. No exception text, banner, header, body or resolved address leaves this class, and no credential is requested.

using System.Diagnostics;
using System.Net.Security;
using System.Security.Authentication;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>The result of one probe: the generic code, the HTTP status seen (if any) and the elapsed time.</summary>
/// <param name="ResultCode">One of OK, HOST_NOT_ALLOWED, PRIVATE_ADDRESS, DNS_FAILED, CONNECT_FAILED, TLS_FAILED, TIMEOUT, HTTP_STATUS, REDIRECT_NOT_FOLLOWED.</param>
/// <param name="HttpStatus">The status code, or null when no response arrived.</param>
/// <param name="ElapsedMs">Elapsed milliseconds.</param>
public sealed record ProbeResult(string ResultCode, int? HttpStatus, int ElapsedMs);

/// <summary>Probes a connection's base URL for reachability.</summary>
public sealed class ConnectionProbe
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly TimeSpan _timeout;
    private readonly IHttpClientFactory _clients;
    private readonly IOutboundUrlAllowlistPolicy _policy;
    private readonly BaseUrlPolicy _baseUrlPolicy;
    private readonly ILogger<ConnectionProbe> _logger;

    /// <summary>Creates the probe.</summary>
    /// <param name="clients">Supplies the definition engine's named client.</param>
    /// <param name="policy">The shared outbound SSRF policy.</param>
    /// <param name="baseUrlPolicy">The C21 base-URL policy of this host.</param>
    /// <param name="logger">Logger (host and code only).</param>
    /// <param name="timeout">The probe timeout; null means 10 seconds (tests shorten it to prove the TIMEOUT code quickly).</param>
    public ConnectionProbe(IHttpClientFactory clients, IOutboundUrlAllowlistPolicy policy, BaseUrlPolicy baseUrlPolicy, ILogger<ConnectionProbe> logger, TimeSpan? timeout = null)
    {
        _timeout = timeout ?? DefaultTimeout;
        _clients = clients;
        _policy = policy;
        _baseUrlPolicy = baseUrlPolicy;
        _logger = logger;
    }

    /// <summary>Probes one base URL.</summary>
    /// <param name="baseUrl">The revision's base URL, loaded by the Runner from its own tables.</param>
    /// <param name="cancellationToken">Cancellation of the whole worker.</param>
    /// <returns>The generic result.</returns>
    public async Task<ProbeResult> ProbeAsync(string baseUrl, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        ProbeResult Done(string code, int? status = null) => new(code, status, (int)Math.Min(int.MaxValue, clock.ElapsedMilliseconds));

        var rule = BaseUrlRule.Check(baseUrl, _baseUrlPolicy);
        if (rule is { } failed)
        {
            return Done(failed.Code == "BASE_URL_PRIVATE_ADDRESS" ? "PRIVATE_ADDRESS" : "HOST_NOT_ALLOWED");
        }

        var uri = new Uri(baseUrl);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_timeout);
        try
        {
            await _policy.ValidateUrlAsync(uri, budget.Token).ConfigureAwait(false);
            using var message = new HttpRequestMessage(HttpMethod.Get, uri);
            message.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            using var response = await _clients.CreateClient(HttpDefinitionEngine.HttpClientName)
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false);
            await DrainAsync(response, budget.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            _logger.LogInformation("Connection probe: host {Host} answered {Status}.", uri.IdnHost, status);
            return status is >= 300 and < 400 ? Done("REDIRECT_NOT_FOLLOWED", status) : response.IsSuccessStatusCode ? Done("OK", status) : Done("HTTP_STATUS", status);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Done("TIMEOUT");
        }
        catch (UnauthorizedTargetException ex)
        {
            return Done(Map(ex));
        }
        catch (HttpRequestException ex)
        {
            return Done(ex.InnerException switch
            {
                UnauthorizedTargetException target => Map(target),
                AuthenticationException or IOException { InnerException: AuthenticationException } => "TLS_FAILED",
                _ when ex.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase) => "TLS_FAILED",
                _ => "CONNECT_FAILED",
            });
        }
    }

    /// <summary>Maps the outbound policy's refusal onto a generic code (the exception text itself is never kept).</summary>
    private static string Map(UnauthorizedTargetException ex) =>
        ex.Message.Contains("DNS resolution failed", StringComparison.Ordinal) ? "DNS_FAILED"
        : ex.Message.Contains("private", StringComparison.Ordinal) ? "PRIVATE_ADDRESS"
        : "HOST_NOT_ALLOWED";

    /// <summary>Reads and discards at most 64 KiB of the body, then lets the response close.</summary>
    private static async Task DrainAsync(HttpResponseMessage response, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[8192];
        var total = 0;
        while (total < 64 * 1024)
        {
            var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }
    }
}
