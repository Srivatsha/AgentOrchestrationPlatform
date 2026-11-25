// File: ConnectionProbe.cs
// The reachability probe of "test connection" (build-connector-framework D11; controls C21, C28). Runner only. It answers ONE question about a base URL:
// can this platform reach it, under the same egress rules a real call uses? Steps, in order, each with its own generic result code:
//   1. the base URL rules (scheme, port, userinfo, private literal, host allow-list): HOST_NOT_ALLOWED or PRIVATE_ADDRESS;
//   2. DNS and the private-address rule through the shared outbound policy: DNS_FAILED or PRIVATE_ADDRESS;
//   3. ONE unauthenticated GET of the base URL through the definition engine's client (redirects off, no proxy), 10 s timeout, allowed ports only:
//      CONNECT_FAILED, TLS_FAILED, TIMEOUT, REDIRECT_NOT_FOLLOWED (3xx), HTTP_STATUS (any other non-2xx), OK.
// The response is never read beyond a 64 KiB drain and nothing the upstream sent is kept: the result is a code, the HTTP status number and the elapsed
// milliseconds. No exception text, banner, header, body or resolved address leaves this class.
// build-connection-wizard (W11 to W13): SendAsync also sends a validated TEST REQUEST path (GET or HEAD only) under the same rules, binds the credential to the final URL's host (the
// connect callback asserts it), treats EVERY 3xx as REDIRECT_NOT_FOLLOWED (same host included; the Location header is never read) and builds a bounded type-skeleton preview.
// build-connector-credentials part 2: the probe accepts an OPTIONAL credential (a ConnectorCredential the caller leased through the Broker for this test) and
// applies it with the very placement code a real call uses; the answers stay generic: OK, HTTP_STATUS with 401 or 403 (the target rejected the credential),
// or CONNECT_FAILED, TLS_FAILED, TIMEOUT, DNS_FAILED (unreachable). The probe does not lease: the Runner's test worker leases the credential from the Broker's
// run-less probe route (part 3: POST /credentials/probe) and passes it here, revoking the lease afterwards.

using System.Diagnostics;
using System.Net.Security;
using System.Security.Authentication;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>The result of one probe: the generic code, the HTTP status seen (if any) and the elapsed time.</summary>
/// <param name="ResultCode">One of OK, HOST_NOT_ALLOWED, PRIVATE_ADDRESS, DNS_FAILED, CONNECT_FAILED, TLS_FAILED, TIMEOUT, HTTP_STATUS, REDIRECT_NOT_FOLLOWED.</param>
/// <param name="HttpStatus">The status code, or null when no response arrived.</param>
/// <param name="ElapsedMs">Elapsed milliseconds.</param>
public sealed record ProbeResult(string ResultCode, int? HttpStatus, int ElapsedMs);

/// <summary>What the probe sends (build-connection-wizard): the base URL (rules re-checked), the final URL under it, GET or HEAD, an optional bound credential and whether to build a preview.</summary>
/// <param name="BaseUrl">The revision's base URL.</param>
/// <param name="FinalUrl">The URL requested: the base URL itself (reachability) or base URL plus the validated test path.</param>
/// <param name="Method">GET or HEAD; anything else is refused before any socket.</param>
/// <param name="Credential">The leased credential, or null for an unauthenticated request.</param>
/// <param name="ReadPreview">True to read up to 64 KiB of the body and build the type-skeleton preview (a GET test request or sample request).</param>
/// <param name="SamplePath">For a SAMPLE request: the validated path and query RELATIVE to the base URL; when set, the probe also builds the operation proposal (structure only). Null otherwise.</param>
public sealed record ProbeSend(string BaseUrl, string FinalUrl, HttpMethod Method, ConnectorCredential? Credential, bool ReadPreview, string? SamplePath = null);

/// <summary>The probe's answer: the generic result and the bounded preview (null when none was built).</summary>
/// <param name="Result">The generic code, status and elapsed time.</param>
/// <param name="PreviewJson">The type skeleton or type-and-length text (at most 512 characters, valid JSON), or null.</param>
/// <param name="ProposalJson">The operation proposal of a sample request (method, path template, parameter names and types, response schema; no values), or null.</param>
/// <param name="BytesRead">The number of body bytes read (at most 64 KiB), for the fetch audit record.</param>
public sealed record ProbeOutcome(ProbeResult Result, string? PreviewJson, string? ProposalJson = null, int BytesRead = 0);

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
    /// <param name="credential">
    /// The credential leased for this probe (build-connector-credentials), applied to the one GET by the same placement code a real call uses, or null for the
    /// unauthenticated probe. A 401 or 403 from the target comes back as HTTP_STATUS with that status: the credential was rejected. Never a body, header or value.
    /// </param>
    /// <remarks>Steps: the reachability case of <see cref="SendAsync"/>: one GET of the base URL itself, the credential (when any) bound to the base URL's own host, nothing read beyond the drain.</remarks>
    public async Task<ProbeResult> ProbeAsync(string baseUrl, CancellationToken cancellationToken, ConnectorCredential? credential = null) =>
        (await SendAsync(new ProbeSend(baseUrl, baseUrl, HttpMethod.Get, credential, ReadPreview: false), cancellationToken).ConfigureAwait(false)).Result;

    /// <summary>Sends the ONE probe request (build-connection-wizard: reachability, test request or sample request) under the outbound rules.</summary>
    /// <param name="send">What to send.</param>
    /// <param name="cancellationToken">Cancellation of the whole worker.</param>
    /// <returns>The generic result and, when asked, the bounded response preview.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Re-check the base URL rules (C21: scheme, port, userinfo, and the fixed protections: metadata or link-local literal, loopback outside Development, platform endpoint; no host list) and require the final URL to be under that base URL (origin and base path).
    /// 2. Pre-flight the egress policy (DNS and the private-address rule), then one request with redirects off, no proxy, no cookies, the credential applied by the placement code a real call uses
    ///    and BOUND to the final URL's host (the connect callback asserts it). Only GET and HEAD are ever sent; the 10 second budget covers everything.
    /// 3. EVERY 3xx is REDIRECT_NOT_FOLLOWED, same host included: the Location header is never read into any field or log.
    /// 4. The body is read through a 64 KiB bound for a preview (or drained up to 64 KiB), JSON bodies become a type skeleton, and nothing else of the response is kept.
    /// </remarks>
    public async Task<ProbeOutcome> SendAsync(ProbeSend send, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var bytesRead = 0;
        ProbeOutcome Done(string code, int? status = null, string? preview = null, string? proposal = null) => new(new ProbeResult(code, status, (int)Math.Min(int.MaxValue, clock.ElapsedMilliseconds)), preview, proposal, bytesRead);

        var rule = BaseUrlRule.Check(send.BaseUrl, _baseUrlPolicy);
        if (rule is { } failed)
        {
            return Done(failed.Code == "BASE_URL_PRIVATE_ADDRESS" ? "PRIVATE_ADDRESS" : "HOST_NOT_ALLOWED");
        }

        if (send.Method != HttpMethod.Get && send.Method != HttpMethod.Head)
        {
            return Done("CONNECT_FAILED");
        }

        if (!string.Equals(send.BaseUrl, send.FinalUrl, StringComparison.Ordinal) && DefinitionRequestBuilder.OriginCheck(send.BaseUrl, send.FinalUrl) is not null)
        {
            return Done("CONNECT_FAILED");
        }

        var uri = new Uri(send.FinalUrl);
        CredentialHost? boundHost = null;
        if (send.Credential is not null)
        {
            boundHost = CredentialHostNormalizer.FromUrl(uri).Value;
            if (boundHost is null)
            {
                return Done("CONNECT_FAILED");
            }
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(_timeout);
        try
        {
            await _policy.ValidateUrlAsync(uri, budget.Token).ConfigureAwait(false);
            using var message = new HttpRequestMessage(send.Method, send.Credential?.ApplyToUri(uri) ?? uri);
            message.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            send.Credential.ApplyHeaders(message);
            if (boundHost is not null)
            {
                message.Options.Set(ConnectorRequestOptions.CredentialBoundHost, boundHost);
            }

            using var response = await _clients.CreateClient(HttpDefinitionEngine.HttpClientName)
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                _logger.LogInformation("Connection probe: host {Host} answered {Status}.", uri.IdnHost, status);
                return Done("REDIRECT_NOT_FOLLOWED", status);
            }

            string? preview = null;
            string? proposal = null;
            if (send.ReadPreview && send.Method == HttpMethod.Get)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false);
                var (data, truncated) = await TestResponsePreview.ReadBoundedAsync(stream, TestResponsePreview.MaxBodyBytes, budget.Token).ConfigureAwait(false);
                bytesRead = data.Length;
                var scrub = send.Credential?.ScrubValues() ?? Array.Empty<string>();
                preview = TestResponsePreview.Build(data, truncated, response.Content.Headers.ContentType?.MediaType, scrub);
                if (send.SamplePath is not null)
                {
                    // A non-success answer (the API's own 401, say) still gives the method, path and parameters, but no response shape.
                    proposal = SampleRequestProposalBuilder.Build("GET", send.SamplePath, response.IsSuccessStatusCode ? data : Array.Empty<byte>(), truncated, response.Content.Headers.ContentType?.MediaType, scrub);
                }
            }
            else
            {
                await DrainAsync(response, budget.Token).ConfigureAwait(false);
                if (send.SamplePath is not null)
                {
                    proposal = SampleRequestProposalBuilder.Build("HEAD", send.SamplePath, ReadOnlySpan<byte>.Empty, false, null, Array.Empty<string>());
                }
            }

            _logger.LogInformation("Connection probe: host {Host} answered {Status}.", uri.IdnHost, status);
            return response.IsSuccessStatusCode ? Done("OK", status, preview, proposal) : Done("HTTP_STATUS", status, preview, proposal);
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

    /// <summary>Maps the outbound policy's refusal onto a generic code by its structured reason, never by message text (S7).</summary>
    private static string Map(UnauthorizedTargetException ex) => ex.Reason switch
    {
        TargetRejectionReason.DnsFailed => "DNS_FAILED",
        TargetRejectionReason.PrivateAddress => "PRIVATE_ADDRESS",
        _ => "HOST_NOT_ALLOWED",
    };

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
