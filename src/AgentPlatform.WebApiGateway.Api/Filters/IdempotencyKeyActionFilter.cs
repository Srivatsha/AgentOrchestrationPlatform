// File: IdempotencyKeyActionFilter.cs
// The mechanism behind component-technical-specification.md §3's Design & build checklist: "every
// write endpoint accepts an Idempotency-Key header and de-duplicates on it." Applied via
// [ServiceFilter(typeof(IdempotencyKeyActionFilter))] on RunsController.StartRun and
// ApprovalsController.Resolve - the two write endpoints this component exposes.
//
// REVISED (post security-agent review of this chunk): the original shape looked up an existing
// record BEFORE running the action and saved the result AFTER - a read-then-execute-then-insert
// race that does not close the exact concurrent-retry scenario this mechanism exists to prevent
// (two requests carrying the same key can both pass the pre-check and both execute, producing two
// real runs, before either one's insert lands). This version reserves the key via
// IIdempotencyStore.TryReserveAsync BEFORE calling next() - the real database constraint is the
// concurrency guard, not a prior read - and completes or releases the reservation afterward.
//
// DESIGN NOTE on what gets hashed: this filter runs as an MVC action filter, which executes
// AFTER model binding has already consumed the request body stream - re-reading raw bytes here
// would require a separate body-buffering middleware ahead of the entire MVC pipeline for every
// request, most of which have no Idempotency-Key at all. Instead, this filter hashes the
// MODEL-BOUND action arguments (context.ActionArguments), serialized deterministically - this
// detects "the same key was reused for a materially different request" exactly as reliably as
// hashing raw bytes would, since two requests that bind to the same object graph are, by
// definition, the same request from this component's point of view; the only cases a raw-byte
// hash could distinguish that this cannot (differing whitespace/key order in equivalent JSON) are
// not "different requests" in any sense that matters to a caller.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Api.Filters;

/// <summary>De-duplicates a write endpoint call on its caller-supplied <c>Idempotency-Key</c> header.</summary>
public sealed partial class IdempotencyKeyActionFilter : IAsyncActionFilter
{
    /// <summary>The HTTP request header this filter reads the caller-supplied idempotency key from.</summary>
    private const string HeaderName = "Idempotency-Key";

    /// <summary>The maximum accepted key length - matches <c>execution.IdempotencyKeys.IdempotencyKey</c>'s <c>NVARCHAR(200)</c> column exactly, so an over-long header is rejected here rather than failing as a confusing database truncation error inside <see cref="EfIdempotencyStore"/>.</summary>
    private const int MaxKeyLength = 200;

    /// <summary>Durable idempotency-key storage.</summary>
    private readonly IIdempotencyStore _store;
    /// <summary>The real, already-resolved ambient tenant (this filter runs after TenantResolutionMiddleware, per Program.cs's pipeline ordering).</summary>
    private readonly ITenantContextAccessor _tenantContextAccessor;
    /// <summary>Structured logger for idempotency-related decisions (OWASP A09).</summary>
    private readonly ILogger<IdempotencyKeyActionFilter> _logger;

    /// <summary>Creates the filter over the idempotency store and the ambient tenant accessor.</summary>
    /// <param name="store">Durable idempotency-key storage.</param>
    /// <param name="tenantContextAccessor">The real, already-resolved ambient tenant (this filter
    /// runs after TenantResolutionMiddleware, per Program.cs's pipeline ordering).</param>
    /// <param name="logger">Structured logger for idempotency-related decisions (OWASP A09).</param>
    public IdempotencyKeyActionFilter(IIdempotencyStore store, ITenantContextAccessor tenantContextAccessor, ILogger<IdempotencyKeyActionFilter> logger)
    {
        _store = store;
        _tenantContextAccessor = tenantContextAccessor;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require the Idempotency-Key header, well-formed (non-empty, at most 200 printable-ASCII
    ///    characters - matching the storage column exactly); reject with 400 otherwise, before
    ///    ever touching the database.
    /// 2. Attempt to RESERVE the key (IIdempotencyStore.TryReserveAsync) - this is the real
    ///    concurrency guard, before the action has run.
    /// 3. Lost the race, still in flight: a concurrent request is actively executing this exact
    ///    key right now - report 409, never replay (there is nothing to replay yet) and never
    ///    execute a second time.
    /// 4. Lost the race, already completed: compare the stored request-body hash - matching means
    ///    replay the cached response verbatim; differing means reject with 422, per
    ///    IdempotencyKeyReusedException's own rationale.
    /// 5. Won the race: run the action. An unhandled exception, or a non-2xx result, releases the
    ///    reservation (so the same key remains usable for a genuine retry rather than being frozen
    ///    as a permanent failure or a transient-error cache entry); a 2xx result completes the
    ///    reservation with the real response, so a subsequent retry with the same key replays it
    ///    instead of re-executing.
    /// </remarks>
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!context.HttpContext.Request.Headers.TryGetValue(HeaderName, out var headerValues))
        {
            context.Result = BadRequest("idempotency_key_required", $"The '{HeaderName}' header is required on this endpoint.");
            return;
        }

        var idempotencyKey = headerValues.ToString();
        if (!IsWellFormedKey(idempotencyKey))
        {
            context.Result = BadRequest(
                "idempotency_key_malformed",
                $"The '{HeaderName}' header must be 1-{MaxKeyLength} printable, non-whitespace ASCII characters.");
            return;
        }

        var tenantId = new Domain.ValueObjects.TenantId(_tenantContextAccessor.Current.Value);
        var endpoint = $"{context.HttpContext.Request.Method} {context.HttpContext.Request.Path.Value}";
        var requestHash = ComputeRequestHash(context.ActionArguments);
        var cancellationToken = context.HttpContext.RequestAborted;

        var reservation = await _store.TryReserveAsync(tenantId, endpoint, idempotencyKey, requestHash, cancellationToken).ConfigureAwait(false);
        if (!reservation.Reserved)
        {
            var existing = reservation.Existing!;

            if (existing.ResponseStatusCode == IIdempotencyStore.InFlightStatusCode)
            {
                _logger.LogInformation(
                    "Idempotency-Key {IdempotencyKey} for endpoint {Endpoint} is already being processed by a concurrent request.",
                    idempotencyKey, endpoint);
                context.Result = new ObjectResult(new
                {
                    error = "idempotency_key_in_progress",
                    message = "A request with this Idempotency-Key is already being processed. Retry shortly."
                })
                { StatusCode = StatusCodes.Status409Conflict };
                return;
            }

            if (!requestHash.AsSpan().SequenceEqual(existing.RequestBodyHash))
            {
                _logger.LogWarning(
                    "Idempotency-Key {IdempotencyKey} reused for endpoint {Endpoint} with a different request body.",
                    idempotencyKey, endpoint);
                context.Result = new ObjectResult(new { error = "idempotency_key_reused", message = new IdempotencyKeyReusedException(idempotencyKey).Message })
                {
                    StatusCode = StatusCodes.Status422UnprocessableEntity
                };
                return;
            }

            _logger.LogInformation("Replaying cached response for Idempotency-Key {IdempotencyKey} on endpoint {Endpoint}.", idempotencyKey, endpoint);
            context.Result = new ContentResult
            {
                StatusCode = existing.ResponseStatusCode,
                Content = existing.ResponseBodyJson ?? string.Empty,
                ContentType = existing.ResponseBodyJson is null ? null : "application/json"
            };
            return;
        }

        ActionExecutedContext executed;
        try
        {
            executed = await next().ConfigureAwait(false);
        }
        catch
        {
            await _store.ReleaseAsync(tenantId, endpoint, idempotencyKey, cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (executed.Exception is not null && !executed.ExceptionHandled)
        {
            await _store.ReleaseAsync(tenantId, endpoint, idempotencyKey, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (executed.Result is IStatusCodeActionResult statusResult)
        {
            var statusCode = statusResult.StatusCode ?? StatusCodes.Status200OK;
            if (statusCode is >= 200 and < 300)
            {
                // Web defaults (camelCase), matching what MVC writes for the original response. A replay
                // has to be byte-for-byte what the first caller got: with the plain defaults a client
                // reading "runId" found nothing on a retry, because the stored copy said "RunId".
                var bodyJson = executed.Result is ObjectResult { Value: not null } objectResult
                    ? JsonSerializer.Serialize(objectResult.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                    : null;
                await _store.CompleteAsync(tenantId, endpoint, idempotencyKey, statusCode, bodyJson, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        // Non-2xx (429/503/validation problems/etc.) or an unrecognized result shape: release the
        // reservation rather than freezing a transient or business-rule failure as a permanent
        // cached response - the caller should be able to retry the same key and get a fresh attempt.
        await _store.ReleaseAsync(tenantId, endpoint, idempotencyKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Builds a 400 Bad Request result with a stable, machine-readable error code.</summary>
    /// <param name="error">A short, stable error code for programmatic handling.</param>
    /// <param name="message">A human-readable explanation.</param>
    private static ObjectResult BadRequest(string error, string message) =>
        new(new { error, message }) { StatusCode = StatusCodes.Status400BadRequest };

    /// <summary>Reports whether the given header value is a safe, storable idempotency key.</summary>
    /// <param name="value">The raw header value.</param>
    /// <returns><c>true</c> if 1-200 characters, all printable non-whitespace ASCII (no control characters, no leading/trailing whitespace).</returns>
    private static bool IsWellFormedKey(string value) =>
        value.Length is > 0 and <= MaxKeyLength && WellFormedKeyPattern().IsMatch(value);

    /// <summary>Printable ASCII, excluding whitespace and control characters - matches RFC 7230 <c>token</c>-like header value hygiene.</summary>
    [GeneratedRegex("^[\\x21-\\x7E]+$")]
    private static partial Regex WellFormedKeyPattern();

    /// <summary>Computes a stable SHA-256 hash of the bound, JSON-serializable action arguments.</summary>
    /// <param name="actionArguments">The model-bound arguments MVC resolved for this action call.</param>
    /// <returns>A 32-byte SHA-256 digest.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Exclude CancellationToken and any injected service (interface-typed) arguments - only
    ///    the caller-supplied, JSON-bindable arguments represent "the request," per this file's
    ///    own design note above.
    /// 2. Serialize the remaining arguments, sorted by parameter name for determinism regardless
    ///    of ASP.NET Core's internal argument ordering.
    /// 3. Hash the resulting UTF-8 bytes with SHA-256.
    /// </remarks>
    private static byte[] ComputeRequestHash(IDictionary<string, object?> actionArguments)
    {
        var relevant = actionArguments
            .Where(kvp => kvp.Value is not CancellationToken && kvp.Value is not null && !kvp.Value.GetType().IsInterface)
            .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        var json = JsonSerializer.Serialize(relevant);
        return SHA256.HashData(Encoding.UTF8.GetBytes(json));
    }
}
