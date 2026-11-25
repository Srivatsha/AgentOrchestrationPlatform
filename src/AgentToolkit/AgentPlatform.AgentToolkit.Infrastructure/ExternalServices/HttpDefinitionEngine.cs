// File: HttpDefinitionEngine.cs
// The HTTP engine of the definition path (build-connector-framework D6 steps 5 to 7; controls C19, C20, C31, C33, C35). Runner only: the Platform
// API registers no client of this name (C27). It sends GET (or HEAD) requests through the NEW named client "AgentToolkit.HttpEngine", whose
// primary handler shares the SSRF-safe connect callback and OutboundUrlAllowlistPolicy with the legacy connector, with:
//   * redirects off (3xx is REDIRECT_NOT_FOLLOWED), automatic decompression off, no proxy, no cookies;
//   * a byte cap per response read as a STREAM (the cap, default 8 MiB, at most 32 MiB: RESPONSE_TOO_LARGE above it);
//   * a total call budget (the smaller of the manifest timeout and 30 s) across every page: TIMEOUT when it runs out;
//   * paging exactly as the manifest declares (cursor or offset query parameter, or a Link rel=next header), at most 10 pages, a next URL that
//     must pass the same origin check as the first (PAGING_ORIGIN_MISMATCH otherwise);
//   * a circuit breaker and rate limit per tenant AND host:port (Polly and a sliding window), plus a separate platform-wide ceiling per host:port, so a
//     degraded upstream cannot cascade and one tenant cannot trip or exhaust another tenant's calls to a shared host (S3).
// No header comes from model output: the manifest's static headers plus Accept and Accept-Encoding only. Logs hold the host, status, counts and
// ids only: never a URL, query, header, body or record (C35). The request URLs are built by DefinitionRequestBuilder, never here.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>Circuit breakers and sliding-window rate limits for the HTTP engine, keyed by tenant scope plus host and port, with a platform-wide ceiling per host.</summary>
public sealed class HttpEngineResilience
{
    /// <summary>The platform rate limit per host and minute; a manifest may only lower it.</summary>
    public const int PlatformRequestsPerMinute = 600;

    /// <summary>The ceiling on all tenants together per host and minute (S3): no number of tenants can send one upstream more than this.</summary>
    public const int PlatformWideRequestsPerMinute = 3000;

    private readonly ConcurrentDictionary<string, AsyncCircuitBreakerPolicy<HttpResponseMessage>> _breakers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, LinkedList<long>> _windows = new(StringComparer.OrdinalIgnoreCase);
    private readonly int _failureThreshold;
    private readonly TimeSpan _breakDuration;

    /// <summary>Creates the resilience state.</summary>
    /// <param name="options">The toolkit options (breaker threshold and duration).</param>
    public HttpEngineResilience(IOptions<AgentToolkitOptions> options)
    {
        _failureThreshold = Math.Max(2, options.Value.CircuitBreakerFailureThreshold);
        _breakDuration = TimeSpan.FromSeconds(Math.Max(1, options.Value.CircuitBreakerDurationOfBreakSeconds));
    }

    /// <summary>The circuit breaker of one tenant scope and one host and port (a failing upstream opens only that tenant's circuit).</summary>
    /// <param name="scopeKey">The tenant scope, or null for the shared one.</param>
    /// <param name="hostKey">Host and port.</param>
    /// <returns>The breaker policy.</returns>
    public AsyncCircuitBreakerPolicy<HttpResponseMessage> BreakerFor(string? scopeKey, string hostKey) =>
        _breakers.GetOrAdd((scopeKey ?? "-") + "|" + hostKey, _ => Policy
            .HandleResult<HttpResponseMessage>(r => (int)r.StatusCode >= 500)
            .Or<HttpRequestException>()
            .CircuitBreakerAsync(_failureThreshold, _breakDuration));

    /// <summary>Takes one slot of the tenant's per-host window and one of the platform-wide per-host window.</summary>
    /// <param name="scopeKey">The tenant scope, or null for the shared one.</param>
    /// <param name="hostKey">Host and port.</param>
    /// <param name="perMinute">The limit (the manifest's value lowered to the platform's).</param>
    /// <returns>False when either window is full (the tenant slot is not kept when the platform-wide one is refused).</returns>
    public bool TryAcquire(string? scopeKey, string hostKey, int perMinute)
    {
        var tenantKey = (scopeKey ?? "-") + "|" + hostKey;
        if (!TakeSlot(tenantKey, Math.Min(perMinute, PlatformRequestsPerMinute)))
        {
            return false;
        }

        if (TakeSlot("*|" + hostKey, PlatformWideRequestsPerMinute))
        {
            return true;
        }

        // Steps: the ceiling refused, so give back the tenant slot just taken; a refused call must not use the tenant's allowance.
        ReleaseNewest(tenantKey);
        return false;
    }

    /// <summary>The number of live (unexpired) slots in one tenant's window for a host; used by tests to prove a refused call kept no slot.</summary>
    /// <param name="scopeKey">The tenant scope, or null for the shared one.</param>
    /// <param name="hostKey">Host and port.</param>
    /// <returns>The slot count.</returns>
    internal int TenantSlotCount(string? scopeKey, string hostKey)
    {
        var window = _windows.GetOrAdd((scopeKey ?? "-") + "|" + hostKey, _ => new LinkedList<long>());
        lock (window)
        {
            return window.Count;
        }
    }

    /// <summary>Takes one slot of a window if it has room.</summary>
    /// <param name="windowKey">The window.</param>
    /// <param name="limit">The per-minute limit.</param>
    /// <returns>True when a slot was taken.</returns>
    private bool TakeSlot(string windowKey, int limit)
    {
        var window = _windows.GetOrAdd(windowKey, _ => new LinkedList<long>());
        var now = Stopwatch.GetTimestamp();
        var span = Stopwatch.Frequency * 60;
        lock (window)
        {
            while (window.Count > 0 && now - window.First!.Value > span)
            {
                window.RemoveFirst();
            }

            if (window.Count >= limit)
            {
                return false;
            }

            window.AddLast(now);
            return true;
        }
    }

    /// <summary>Removes the most recently taken slot of a window.</summary>
    /// <param name="windowKey">The window.</param>
    private void ReleaseNewest(string windowKey)
    {
        if (_windows.TryGetValue(windowKey, out var window))
        {
            lock (window)
            {
                if (window.Count > 0)
                {
                    window.RemoveLast();
                }
            }
        }
    }
}

/// <summary>Runs a definition operation over HTTP.</summary>
public sealed class HttpDefinitionEngine : IHttpDefinitionEngine
{
    /// <summary>The named HttpClient of the definition path.</summary>
    public const string HttpClientName = "AgentToolkit.HttpEngine";

    private const int MaxBytesLimit = 32 * 1024 * 1024;

    private readonly IHttpClientFactory _clients;
    private readonly IOutboundUrlAllowlistPolicy _policy;
    private readonly HttpEngineResilience _resilience;
    private readonly AgentToolkitOptions _options;
    private readonly ILogger<HttpDefinitionEngine> _logger;

    /// <summary>Creates the engine.</summary>
    /// <param name="clients">Supplies the named client.</param>
    /// <param name="policy">The shared outbound SSRF policy (pre-flight check; the connect callback checks again).</param>
    /// <param name="resilience">Per-host breakers and rate limits.</param>
    /// <param name="options">The toolkit options.</param>
    /// <param name="logger">Logger (host, status, counts only).</param>
    public HttpDefinitionEngine(IHttpClientFactory clients, IOutboundUrlAllowlistPolicy policy, HttpEngineResilience resilience, IOptions<AgentToolkitOptions> options, ILogger<HttpDefinitionEngine> logger)
    {
        _clients = clients;
        _policy = policy;
        _resilience = resilience;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Start the total call budget (manifest timeout, at most 30 s) and the record sink.
    /// 2. For each page (at most the configured page limit): pre-flight the URL with the egress policy, take a rate slot, send through the tenant's
    ///    circuit breaker for the host with redirects off, check status, content type and encoding, read the body as a stream up to the byte cap, parse JSON
    ///    (depth 64) and take records up to cap + 1 in total.
    /// 3. Work out the next page from the manifest's paging block; a Link or cursor URL must pass the origin check. Stop at cap + 1 records, when
    ///    there is no next page, or at the page limit (then MoreAvailable says the result is truncated).
    /// 4. Map every failure to a stable code; the budget running out is TIMEOUT, a caller cancel is rethrown.
    /// </remarks>
    public async Task<HttpEngineResult> ExecuteAsync(HttpEngineRequest request, CancellationToken cancellationToken)
    {
        var byteCap = Math.Min(Math.Max(1024, Math.Min(request.MaxResponseBytes, _options.HttpEngineMaxResponseBytes)), MaxBytesLimit);
        var maxPages = Math.Clamp(_options.HttpEngineMaxPages, 1, 10);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(request.TimeoutSeconds, 1, 30)));

        var records = new List<JsonElement>();
        var pages = 0;
        long bytes = 0;
        var url = request.FirstUrl;
        var moreAvailable = false;
        string? lastCursor = null;
        try
        {
            while (true)
            {
                pages++;
                var page = await FetchPageAsync(request, url, byteCap, records, pages, budget.Token).ConfigureAwait(false);
                bytes += page.Bytes;
                if (page.Failure is { } failure)
                {
                    return HttpEngineResult.Fail(failure.Code, failure.Message, pages, bytes);
                }

                var next = NextUrl(request, url, records.Count, page, lastCursor, out var nextCursor, out var mismatch);
                if (mismatch)
                {
                    return HttpEngineResult.Fail(DefinitionRunCodes.PagingOriginMismatch, "The upstream pointed paging at another origin; the call was stopped.", pages, bytes);
                }

                lastCursor = nextCursor ?? lastCursor;
                if (next is null || records.Count > request.EffectiveCap)
                {
                    break;
                }

                if (pages >= maxPages)
                {
                    moreAvailable = true;
                    break;
                }

                url = next;
            }
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return HttpEngineResult.Fail(DefinitionRunCodes.Timeout, "The call took longer than its time budget.", pages, bytes);
        }
        catch (UnauthorizedTargetException)
        {
            return HttpEngineResult.Fail(DefinitionRunCodes.HostNotAllowed, "The target host is not allowed.", pages, bytes);
        }
        catch (BrokenCircuitException)
        {
            return HttpEngineResult.Fail(DefinitionRunCodes.RateLimited, "The upstream is temporarily not called after repeated failures.", pages, bytes);
        }
        catch (HttpRequestException ex) when (ex.InnerException is UnauthorizedTargetException)
        {
            return HttpEngineResult.Fail(DefinitionRunCodes.HostNotAllowed, "The target host is not allowed.", pages, bytes);
        }
        catch (HttpRequestException)
        {
            return HttpEngineResult.Fail(DefinitionRunCodes.ConnectFailed, "The upstream could not be reached.", pages, bytes);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HttpEngineResult.Fail(DefinitionRunCodes.Timeout, "The call took longer than its time budget.", pages, bytes);
        }

        _logger.LogInformation("Definition call finished: host {Host}, {Pages} page(s), {Records} record(s), {Bytes} byte(s).", HostOf(request.FirstUrl), pages, records.Count, bytes);

        // build-connector-credentials: an upstream that echoes the credential (a body that reflects a header, a query string or the Basic value) must not carry it
        // into step output, an artifact or the model's context: every record is scrubbed of the exact leased values (length six or more) before it leaves the engine.
        if (request.Credential is { } credential && credential.ScrubValues() is { Count: > 0 } scrubValues)
        {
            for (var i = 0; i < records.Count; i++)
            {
                records[i] = SecretScrubber.ScrubRecord(records[i], scrubValues);
            }
        }

        return new HttpEngineResult(records, null, null, pages, bytes, moreAvailable);
    }

    /// <summary>One fetched page: failure (if any), bytes read, the Link header's next target and the cursor read from the body.</summary>
    private sealed record PageOutcome((string Code, string Message)? Failure, long Bytes, string? LinkNext, string? BodyCursor, int Added);

    /// <summary>Fetches and parses one page and adds its records.</summary>
    private async Task<PageOutcome> FetchPageAsync(HttpEngineRequest request, string url, int byteCap, List<JsonElement> records, int pageNumber, CancellationToken token)
    {
        var uri = new Uri(url);
        await _policy.ValidateUrlAsync(uri, token).ConfigureAwait(false);

        // build-connection-wizard W10: with a credential attached, the binding decision (the approved connection's own destination only) is made again for THIS page's destination (every page, C33) before any slot, socket or
        // header; the host it names is bound to the message so the connect callback can assert it. No guard with a credential still binds to the URL's own host, and an
        // un-normalisable destination is refused: a credential is never sent without a bound host.
        CredentialHost? boundHost = null;
        if (request.Credential is not null)
        {
            if (request.HostGuard is { } guard)
            {
                var (host, decision) = await guard.DecideAsync(uri, token).ConfigureAwait(false);
                if (!decision.MayDeliver || host is null)
                {
                    return new PageOutcome((DefinitionRunCodes.CredentialHostNotAllowed, "The credential is not allowed to be sent to this host."), 0, null, null, 0);
                }

                boundHost = host;
            }
            else
            {
                boundHost = CredentialHostNormalizer.FromUrl(uri).Value;
                if (boundHost is null)
                {
                    return new PageOutcome((DefinitionRunCodes.CredentialHostNotAllowed, "The credential is not allowed to be sent to this host."), 0, null, null, 0);
                }
            }
        }

        var hostKey = uri.IdnHost + ":" + uri.Port;
        if (!_resilience.TryAcquire(request.ScopeKey, hostKey, request.RequestsPerMinute ?? HttpEngineResilience.PlatformRequestsPerMinute))
        {
            return new PageOutcome((DefinitionRunCodes.RateLimited, "The rate limit for this upstream was reached."), 0, null, null, 0);
        }

        var client = _clients.CreateClient(HttpClientName);
        using var response = await _resilience.BreakerFor(request.ScopeKey, hostKey).ExecuteAsync(async ct =>
        {
            // build-connector-credentials: the credential is put on the wire HERE, at send time, and nowhere earlier: the URL that was origin-checked, paged and
            // logged is the credential-free one; a query-placed key exists only on this message's URI.
            using var message = new HttpRequestMessage(string.Equals(request.Operation.Method, "HEAD", StringComparison.Ordinal) ? HttpMethod.Head : HttpMethod.Get, request.Credential?.ApplyToUri(uri) ?? uri);
            foreach (var (name, value) in request.Headers)
            {
                message.Headers.TryAddWithoutValidation(name, value);
            }

            message.Headers.TryAddWithoutValidation("Accept", "application/json");
            message.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            request.Credential.ApplyHeaders(message);
            if (boundHost is not null)
            {
                message.Options.Set(ConnectorRequestOptions.CredentialBoundHost, boundHost);
            }

            return await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }, token).ConfigureAwait(false);

        var status = (int)response.StatusCode;
        _logger.LogDebug("Definition page {Page}: host {Host}, status {Status}.", pageNumber, uri.IdnHost, status);
        if (status is >= 300 and < 400)
        {
            return new PageOutcome((DefinitionRunCodes.RedirectNotFollowed, "The upstream answered with a redirect; redirects are not followed."), 0, null, null, 0);
        }

        if (!response.IsSuccessStatusCode)
        {
            return new PageOutcome((DefinitionRunCodes.UpstreamError, $"The upstream answered with status {status}."), 0, null, null, 0);
        }

        if (string.Equals(request.Operation.Method, "HEAD", StringComparison.Ordinal))
        {
            return new PageOutcome(null, 0, null, null, 0);
        }

        var encodings = response.Content.Headers.ContentEncoding;
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if ((encodings.Count > 0 && !encodings.All(e => string.Equals(e, "identity", StringComparison.OrdinalIgnoreCase)))
            || mediaType is null
            || !(mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)))
        {
            return new PageOutcome((DefinitionRunCodes.ResponseNotJson, "The response is not JSON."), 0, null, null, 0);
        }

        if (response.Content.Headers.ContentLength is { } declared && declared > byteCap)
        {
            return new PageOutcome((DefinitionRunCodes.ResponseTooLarge, "The response is larger than the allowed size."), 0, null, null, 0);
        }

        var body = await ReadCappedAsync(response, byteCap, token).ConfigureAwait(false);
        if (body is null)
        {
            return new PageOutcome((DefinitionRunCodes.ResponseTooLarge, "The response is larger than the allowed size."), byteCap, null, null, 0);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            return new PageOutcome((DefinitionRunCodes.ResponseNotJson, "The response is not valid JSON."), body.Length, null, null, 0);
        }

        using (document)
        {
            var room = request.EffectiveCap + 1 - records.Count;
            if (!RecordExtractor.TryExtract(document.RootElement, request.Operation.RecordsPath, Math.Max(0, room), records, out var added))
            {
                return new PageOutcome((DefinitionRunCodes.ResponseNotJson, "The records were not found in the response."), body.Length, null, null, 0);
            }

            string? cursor = null;
            if (request.Operation.Paging is { Type: "cursor", NextPath: { } nextPath }
                && RecordExtractor.TryResolve(document.RootElement, nextPath, out var cursorElement))
            {
                cursor = cursorElement.ValueKind switch
                {
                    JsonValueKind.String => cursorElement.GetString(),
                    JsonValueKind.Number => cursorElement.GetRawText(),
                    _ => null,
                };
            }

            return new PageOutcome(null, body.Length, LinkNext(response), string.IsNullOrEmpty(cursor) ? null : cursor, added);
        }
    }

    /// <summary>Works out the next page URL from the manifest's paging block.</summary>
    private static string? NextUrl(HttpEngineRequest request, string currentUrl, int collected, PageOutcome page, string? lastCursor, out string? nextCursor, out bool mismatch)
    {
        nextCursor = null;
        mismatch = false;
        var paging = request.Operation.Paging;
        if (paging is null || page.Added == 0 && paging.Type != "link")
        {
            return null;
        }

        switch (paging.Type)
        {
            case "cursor" when page.BodyCursor is { Length: <= 1024 } cursor && cursor != lastCursor && paging.Parameter is { } parameter:
                nextCursor = cursor;
                var withCursor = DefinitionRequestBuilder.WithQuery(request.BaseUrl, request.FirstUrl, parameter, cursor);
                mismatch = !withCursor.IsOk;
                return withCursor.Url;
            case "offset" when paging.Parameter is { } offsetParameter:
                var withOffset = DefinitionRequestBuilder.WithQuery(request.BaseUrl, request.FirstUrl, offsetParameter, collected.ToString(System.Globalization.CultureInfo.InvariantCulture));
                mismatch = !withOffset.IsOk;
                return withOffset.Url;
            case "link" when page.LinkNext is { } link:
                if (DefinitionRequestBuilder.OriginCheck(request.BaseUrl, link) is not null)
                {
                    mismatch = true;
                    return null;
                }

                return link;
            default:
                return null;
        }
    }

    /// <summary>Reads at most <paramref name="cap"/> bytes of the body from the stream.</summary>
    /// <returns>The bytes, or null when the body is longer than the cap.</returns>
    private static async Task<byte[]?> ReadCappedAsync(HttpResponseMessage response, int cap, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > cap)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Reads the target of a <c>Link: &lt;url&gt;; rel="next"</c> header.</summary>
    private static string? LinkNext(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values))
        {
            return null;
        }

        foreach (var part in string.Join(',', values).Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = part.Split(';', StringSplitOptions.TrimEntries);
            if (pieces.Length >= 2 && pieces[0].StartsWith('<') && pieces[0].EndsWith('>')
                && pieces.Skip(1).Any(p => p.Replace(" ", string.Empty, StringComparison.Ordinal).Equals("rel=\"next\"", StringComparison.OrdinalIgnoreCase) || p.Replace(" ", string.Empty, StringComparison.Ordinal).Equals("rel=next", StringComparison.OrdinalIgnoreCase)))
            {
                return pieces[0][1..^1];
            }
        }

        return null;
    }

    /// <summary>The host of a URL for logs and audit (IDN form), or "unknown"; never the path or query.</summary>
    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : "unknown";
}
