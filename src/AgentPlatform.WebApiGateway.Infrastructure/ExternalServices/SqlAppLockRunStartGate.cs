// File: SqlAppLockRunStartGate.cs
// IRunStartGate over a SQL Server application lock, held for one transaction on the request's own
// WebApiGatewayDbContext. An app lock rather than an in-process lock because the Gateway can run as
// several instances; rather than SERIALIZABLE on execution.RunHistory because that would range-lock
// rows other tenants' reads touch. The lock name is per tenant, so tenants never wait on each other.
//
// The count and insert run through this same context, so they sit inside the transaction, and the
// lock is released at commit. That is what lets the next start's count see this start's new row.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>The real <see cref="IRunStartGate"/>, over <c>sp_getapplock</c>.</summary>
public sealed class SqlAppLockRunStartGate : IRunStartGate
{
    /// <summary>How long a start waits its turn. Long enough for a queue of normal starts and one reconcile.</summary>
    private const int LockTimeoutMilliseconds = 10_000;

    /// <summary>The request's context, shared with the repository so its statements join the transaction.</summary>
    private readonly WebApiGatewayDbContext _dbContext;
    /// <summary>Logs a start that gave up waiting.</summary>
    private readonly ILogger<SqlAppLockRunStartGate> _logger;

    /// <summary>Creates the gate over the request's context.</summary>
    /// <param name="dbContext">The request's context.</param>
    /// <param name="logger">Logs a start that gave up waiting.</param>
    public SqlAppLockRunStartGate(WebApiGatewayDbContext dbContext, ILogger<SqlAppLockRunStartGate> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Begin a transaction on the request's context, so the repository's count and insert join it.
    /// 2. Take this tenant's lock for that transaction; giving up is reported as a retryable refusal.
    /// 3. Run the critical section and commit, which also releases the lock.
    /// </remarks>
    public async Task RunExclusiveAsync(TenantId tenantId, Func<Task> critical, CancellationToken cancellationToken = default)
    {
        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        if (!await TryAcquireAsync(tenantId, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning("Tenant {TenantId} start gave up after waiting {TimeoutMs} ms for the run-start lock.", tenantId, LockTimeoutMilliseconds);
            throw new RunQuotaExceededException(tenantId.ToString());
        }

        // Any exception, a quota refusal included, disposes the transaction and rolls it back. The
        // critical section only counts and inserts, so a refusal has nothing worth keeping.
        await critical().ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Takes this tenant's lock for the current transaction.</summary>
    /// <param name="tenantId">The tenant whose lock to take.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <returns><c>true</c> if the lock was granted; <c>false</c> on a timeout, deadlock or refusal.</returns>
    private async Task<bool> TryAcquireAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var result = new SqlParameter("@Result", SqlDbType.Int) { Direction = ParameterDirection.Output };

        await _dbContext.Database.ExecuteSqlRawAsync(
            "EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @Timeout;",
            new object[]
            {
                result,
                new SqlParameter("@Resource", $"run-start-{tenantId.Value:N}"),
                new SqlParameter("@Timeout", LockTimeoutMilliseconds),
            },
            cancellationToken).ConfigureAwait(false);

        // 0 = granted at once, 1 = granted after waiting; negative = not granted.
        return (int)result.Value >= 0;
    }
}
