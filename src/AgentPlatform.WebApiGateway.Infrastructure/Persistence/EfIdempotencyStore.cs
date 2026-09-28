// File: EfIdempotencyStore.cs
// The concrete IIdempotencyStore implementation over execution.IdempotencyKeys - see that
// interface's own file header for the insert-first reservation design (TryReserveAsync /
// CompleteAsync / ReleaseAsync) this class implements.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IIdempotencyStore"/> over <c>execution.IdempotencyKeys</c>.</summary>
public sealed class EfIdempotencyStore : IIdempotencyStore
{
    /// <summary>SQL Server error numbers for a real unique/primary-key constraint violation - the
    /// only <see cref="SqlException"/> shape <see cref="TryReserveAsync"/> treats as "someone else
    /// already reserved this key," per this class's own file header. Any other error (a truncated
    /// column, a broken FK, a deadlock) is rethrown, never silently treated as a benign race -
    /// exactly the over-broad-catch gap security-agent review of this chunk found and this fixes.</summary>
    private static readonly int[] UniqueConstraintViolationErrorNumbers = { 2627, 2601 };

    /// <summary>The scoped EF Core context to read and write through.</summary>
    private readonly WebApiGatewayDbContext _dbContext;
    /// <summary>Logger used to record a benign concurrent-reservation race, for investigation if it recurs unexpectedly often.</summary>
    private readonly ILogger<EfIdempotencyStore> _logger;

    /// <summary>Creates the store over the given context.</summary>
    /// <param name="dbContext">The scoped EF Core context to read and write through.</param>
    /// <param name="logger">Logger used to record a benign concurrent-reservation race, for investigation if it recurs unexpectedly often.</param>
    public EfIdempotencyStore(WebApiGatewayDbContext dbContext, ILogger<EfIdempotencyStore> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Check this SAME DbContext's own local identity map / a real DB read first
    ///    (FindAsync checks local tracking before it queries) - without this, a second
    ///    TryReserveAsync call for the same key against the SAME context instance (e.g. two
    ///    sequential calls within one request scope) throws EF Core's own "already tracked"
    ///    InvalidOperationException BEFORE ever reaching SQL Server, since Add() always creates a
    ///    brand-new tracked instance regardless of what the identity map already holds - the
    ///    identical EF Core behavior build-workflow-registry's own IdempotentTriggerFireLedger
    ///    already found and fixed for the same reason, caught here by this chunk's own real
    ///    integration tests, not assumed away.
    /// 2. If nothing is tracked or persisted yet, attempt to insert a placeholder
    ///    IdempotencyKeyRecord with the in-flight sentinel status, BEFORE the caller has executed
    ///    the guarded action - this is the real concurrency guard for a genuinely concurrent,
    ///    DIFFERENT DbContext instance (a separate request), not a prior SELECT this code would
    ///    have to trust hasn't gone stale under that race.
    /// 3. On success, report Reserved = true - the caller now owns this key and must eventually
    ///    call CompleteAsync or ReleaseAsync.
    /// 4. On a real unique-constraint violation (a concurrent caller's insert already landed
    ///    first), read back the existing row and report it - still in-flight, or already
    ///    completed - rather than treating the violation as this caller's own success. Any other
    ///    database exception (a truncated column, a broken FK, a deadlock unrelated to this key)
    ///    is rethrown, never swallowed as if it were the same benign race.
    /// </remarks>
    public async Task<IdempotencyReservation> TryReserveAsync(
        Domain.ValueObjects.TenantId tenantId,
        string endpoint,
        string idempotencyKey,
        byte[] requestBodyHash,
        CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);

        var alreadyKnown = await _dbContext.IdempotencyKeys
            .FindAsync(new object[] { tenant, endpoint, idempotencyKey }, cancellationToken)
            .ConfigureAwait(false);
        if (alreadyKnown is not null)
        {
            return new IdempotencyReservation(
                Reserved: false,
                Existing: new IdempotentResponseRecord(alreadyKnown.RequestBodyHash, alreadyKnown.ResponseStatusCode, alreadyKnown.ResponseBodyJson));
        }

        var record = new IdempotencyKeyRecord
        {
            TenantId = tenant,
            Endpoint = endpoint,
            IdempotencyKey = idempotencyKey,
            RequestBodyHash = requestBodyHash,
            ResponseStatusCode = IIdempotencyStore.InFlightStatusCode,
            ResponseBodyJson = null,
            CreatedAt = DateTime.UtcNow
        };

        _dbContext.IdempotencyKeys.Add(record);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new IdempotencyReservation(Reserved: true, Existing: null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            _logger.LogInformation(
                "Concurrent reservation race on idempotency key {IdempotencyKey} for endpoint {Endpoint} - a concurrent request reserved it first.",
                idempotencyKey, endpoint);

            _dbContext.Entry(record).State = EntityState.Detached;

            var existing = await TryGetExistingAsync(tenant, endpoint, idempotencyKey, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"Idempotency key '{idempotencyKey}' for endpoint '{endpoint}' hit a unique-constraint violation but no row could be read back - this should be impossible.");

            return new IdempotencyReservation(Reserved: false, Existing: existing);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the tracked reservation row this same call previously inserted via TryReserveAsync.
    /// 2. Overwrite its sentinel status/body with the real, final response.
    /// </remarks>
    public async Task CompleteAsync(
        Domain.ValueObjects.TenantId tenantId,
        string endpoint,
        string idempotencyKey,
        int responseStatusCode,
        string? responseBodyJson,
        CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);
        var record = await _dbContext.IdempotencyKeys
            .FirstOrDefaultAsync(x => x.TenantId == tenant && x.Endpoint == endpoint && x.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);

        if (record is null)
        {
            // The reservation this call expects to complete is gone (a defensive impossibility -
            // nothing in this component deletes a row except ReleaseAsync, which the same request
            // flow would not call after already deciding to complete). Logged, not thrown: a
            // missing row here should not turn a real, already-produced response into a 500.
            _logger.LogWarning(
                "CompleteAsync found no reservation row for idempotency key {IdempotencyKey} on endpoint {Endpoint} - nothing to complete.",
                idempotencyKey, endpoint);
            return;
        }

        record.ResponseStatusCode = responseStatusCode;
        record.ResponseBodyJson = responseBodyJson;
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load and delete the reservation row, if it still exists - a no-op if it's already gone.
    /// </remarks>
    public async Task ReleaseAsync(Domain.ValueObjects.TenantId tenantId, string endpoint, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);
        var record = await _dbContext.IdempotencyKeys
            .FirstOrDefaultAsync(x => x.TenantId == tenant && x.Endpoint == endpoint && x.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);

        if (record is not null)
        {
            _dbContext.IdempotencyKeys.Remove(record);
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reads back an existing row (no-tracking) as an <see cref="IdempotentResponseRecord"/>.</summary>
    private async Task<IdempotentResponseRecord?> TryGetExistingAsync(TenantId tenant, string endpoint, string idempotencyKey, CancellationToken cancellationToken)
    {
        var record = await _dbContext.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenant && x.Endpoint == endpoint && x.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);

        return record is null
            ? null
            : new IdempotentResponseRecord(record.RequestBodyHash, record.ResponseStatusCode, record.ResponseBodyJson);
    }
}
