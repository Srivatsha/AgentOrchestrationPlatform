// File: IntakeRunStarterTests.cs
// The email intake dispatcher's run start and its service permission on the REAL Platform API host (build-email-intake review cycle 1), against the real database,
// the real run-start service (dispatch into a private, unserved Durable Task schema, so started runs stay inert) and the real idempotency store:
//   * EI-R03: one message, one run. The REAL InProcessIntakeRunStarter with CompleteAsync failing, and with a failure right AFTER the run row was inserted, returns the
//     run that exists and a retry starts no second run; a failure BEFORE the insert releases the reservation and a retry starts exactly one; the unique index
//     UX_RunHistory_IntakeMessage refuses a second run row for the same message; an orphaned in-flight reservation with no run is released and retried;
//   * QA-H4: the REAL IntakeServicePermission over the real IPrincipalPermissionChecker: true for svc.queues.add-for-intake; false once the account's permission row
//     is removed or the account deactivated (both restored in finally); false for a code the account does not hold.
// The class shares the non-parallel host collection, because it changes the seeded email-intake account rows for the length of a test.

using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.PlatformApi.InProcess;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>EI-R03 and QA-H4 on the real host.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class IntakeRunStarterTests : IClassFixture<InProcessWorkflowRunTriggerTests.HostFixture>, IAsyncLifetime
{
    private readonly PlatformHostFactory _host;
    private readonly TriggerSeed _seed = new();

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host (no background services).</param>
    public IntakeRunStarterTests(InProcessWorkflowRunTriggerTests.HostFixture fixture) => _host = fixture.Host;

    /// <inheritdoc/>
    public Task InitializeAsync() => RestoreAccountAsync();

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        await RestoreAccountAsync();
        await _seed.CleanupAsync();
    }

    /// <summary>EI-R03: CompleteAsync fails after the run was started: the run id is returned (the reservation is not released), and a retry returns the SAME run;
    /// exactly one run row carries the message.</summary>
    [Fact]
    public async Task FailingComplete_ReturnsRun_RetryStartsNoSecondRun()
    {
        var (tenant, workflow) = await WorkflowAsync();
        var message = Guid.NewGuid();
        var starter = Starter(idempotency: inner => new FailingCompleteStore(inner));

        var first = await starter.StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None);
        var second = await Starter().StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(first, second);
        Assert.Equal(1, await RunsForMessageAsync(message));
    }

    /// <summary>EI-R03: the run-start service fails right AFTER the run row was inserted (a DTF timeout, say): the starter returns the run that exists instead of releasing
    /// the reservation; a retry with a fresh starter returns the same run; one run row.</summary>
    [Fact]
    public async Task FailureAfterRunInsert_NoSecondRun()
    {
        var (tenant, workflow) = await WorkflowAsync();
        var message = Guid.NewGuid();
        var preset = Guid.NewGuid();
        var starter = Starter(runs: inner => new ThrowAfterStart(inner));

        var first = await starter.StartAsync(tenant, workflow, message, "{}", preset, CancellationToken.None);
        var second = await Starter().StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(preset, first);
        Assert.Equal(first, second);
        Assert.Equal(1, await RunsForMessageAsync(message));
    }

    /// <summary>EI-R03: a failure BEFORE any run row exists releases the reservation and propagates; the retry starts exactly one run.</summary>
    [Fact]
    public async Task FailureBeforeInsert_Released_RetryStartsOne()
    {
        var (tenant, workflow) = await WorkflowAsync();
        var message = Guid.NewGuid();
        await Assert.ThrowsAsync<TimeoutException>(() => Starter(runs: _ => new ThrowBeforeStart()).StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(0, await RunsForMessageAsync(message));

        await Starter().StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None);
        Assert.Equal(1, await RunsForMessageAsync(message));
    }

    /// <summary>EI-R03: an orphaned in-flight reservation (a crash between the reservation and the run insert) with no run row is released and the message retried; the
    /// retry after that starts one run.</summary>
    [Fact]
    public async Task OrphanedInFlightReservation_ReleasedThenOneRun()
    {
        var (tenant, workflow) = await WorkflowAsync();
        var message = Guid.NewGuid();
        await _host.Services.GetRequiredService<ITenantScopeRunner>().RunAsync(new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenant), async () =>
        {
            using var scope = _host.Services.CreateScope();
            var idempotency = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(workflow.ToString("N") + "|" + message.ToString("N")));
            Assert.True((await idempotency.TryReserveAsync(new TenantId(tenant), InProcessIntakeRunStarter.IdempotencyEndpoint, InProcessIntakeRunStarter.KeyFor(message), hash)).Reserved);
            return true;
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => Starter().StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None));
        await Starter().StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None);
        Assert.Equal(1, await RunsForMessageAsync(message));
    }

    /// <summary>EI-R03: the UNIQUE filtered index refuses a second run row for the same intake message.</summary>
    [Fact]
    public async Task SecondRunRowForMessage_RefusedByUniqueIndex()
    {
        var (tenant, workflow) = await WorkflowAsync();
        var message = Guid.NewGuid();
        var run = await Starter().StartAsync(tenant, workflow, message, "{}", Guid.NewGuid(), CancellationToken.None);
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, IntakeMessageId) SELECT NEWID(), TenantId, WorkflowVersionId, N'Queued', CONCAT(N'dup-', NEWID()), IntakeMessageId FROM execution.RunHistory WHERE RunId = @R;";
        command.Parameters.AddWithValue("@R", run);
        var ex = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
        Assert.Contains(ex.Number, new[] { 2601, 2627 });
    }

    /// <summary>QA-H4: the real check answers per message from the database: true for svc.queues.add-for-intake; false after the account's permission row is removed;
    /// false while the account is deactivated; false for a code it never held. Every change is restored in finally.</summary>
    [Fact]
    public async Task RealIntakeServicePermission_FollowsTheDatabase()
    {
        var (tenant, _) = await _seed.CreateTenantAsync();
        Assert.True(await HasAsync(tenant, IntakeDispatcherService.QueuePermission));
        Assert.True(await HasAsync(tenant, IntakeDispatcherService.RunPermission));
        Assert.False(await HasAsync(tenant, "svc.runs.start-for-trigger"));
        Assert.False(await HasAsync(tenant, "svc.credentials.probe"));
        try
        {
            await ExecAsync("DELETE FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = @P;", ("@A", IntakeServicePermission.EmailIntakeAccountId), ("@P", IntakeDispatcherService.QueuePermission));
            Assert.False(await HasAsync(tenant, IntakeDispatcherService.QueuePermission));
            Assert.True(await HasAsync(tenant, IntakeDispatcherService.RunPermission));
        }
        finally
        {
            await RestoreAccountAsync();
        }

        Assert.True(await HasAsync(tenant, IntakeDispatcherService.QueuePermission));
        try
        {
            await ExecAsync("UPDATE tenancy.ServiceAccounts SET IsActive = 0 WHERE ServiceAccountId = @A;", ("@A", IntakeServicePermission.EmailIntakeAccountId));
            Assert.False(await HasAsync(tenant, IntakeDispatcherService.QueuePermission));
        }
        finally
        {
            await RestoreAccountAsync();
        }

        Assert.True(await HasAsync(tenant, IntakeDispatcherService.QueuePermission));
    }

    /// <summary>Restores the email-intake account: active, with both of its service permissions.</summary>
    private static Task RestoreAccountAsync() => ExecAsync(@"
UPDATE tenancy.ServiceAccounts SET IsActive = 1 WHERE ServiceAccountId = @A;
IF NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = N'svc.queues.add-for-intake')
    INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@A, N'svc.queues.add-for-intake');
IF NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = N'svc.runs.start-for-intake')
    INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@A, N'svc.runs.start-for-intake');", ("@A", IntakeServicePermission.EmailIntakeAccountId));

    /// <summary>Asks the REAL IntakeServicePermission over the host's real permission checker.</summary>
    private async Task<bool> HasAsync(Guid tenant, string code)
    {
        using var scope = _host.Services.CreateScope();
        var permissions = new IntakeServicePermission(scope.ServiceProvider.GetRequiredService<AgentPlatform.IdentityAccess.Application.Interfaces.IPrincipalPermissionChecker>());
        return await permissions.HasAsync(tenant, code, CancellationToken.None);
    }

    /// <summary>Seeds a tenant with a promoted workflow (cleaned up with the tenant).</summary>
    private async Task<(Guid Tenant, Guid Workflow)> WorkflowAsync()
    {
        var (tenant, user) = await _seed.CreateTenantAsync();
        var (workflow, _) = await _seed.CreateWorkflowAsync(tenant, user);
        return (tenant, workflow);
    }

    /// <summary>The REAL starter over the host's scopes, with the idempotency store and/or the run-start service optionally wrapped.</summary>
    private InProcessIntakeRunStarter Starter(Func<IIdempotencyStore, IIdempotencyStore>? idempotency = null, Func<IWorkflowRunService, IWorkflowRunService>? runs = null) => new(
        new OverridingScopeFactory(_host.Services.GetRequiredService<IServiceScopeFactory>(), idempotency, runs),
        _host.Services.GetRequiredService<ITenantScopeRunner>(),
        new SqlIntakeDispatchStore(() => TestDatabase.ConnectionString()),
        NullLogger<InProcessIntakeRunStarter>.Instance);

    /// <summary>The number of run rows that carry the intake message.</summary>
    private static async Task<int> RunsForMessageAsync(Guid message)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM execution.RunHistory WHERE IntakeMessageId = @M;";
        command.Parameters.AddWithValue("@M", message);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Runs one parameterised SQL batch on the test database.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The host's scopes, with the idempotency store and/or run-start service wrapped.</summary>
    private sealed class OverridingScopeFactory : IServiceScopeFactory
    {
        private readonly IServiceScopeFactory _inner;
        private readonly Func<IIdempotencyStore, IIdempotencyStore>? _idempotency;
        private readonly Func<IWorkflowRunService, IWorkflowRunService>? _runs;

        public OverridingScopeFactory(IServiceScopeFactory inner, Func<IIdempotencyStore, IIdempotencyStore>? idempotency, Func<IWorkflowRunService, IWorkflowRunService>? runs)
        {
            _inner = inner;
            _idempotency = idempotency;
            _runs = runs;
        }

        public IServiceScope CreateScope() => new Scope(_inner.CreateScope(), this);

        private sealed class Scope : IServiceScope, IServiceProvider
        {
            private readonly IServiceScope _scope;
            private readonly OverridingScopeFactory _owner;

            public Scope(IServiceScope scope, OverridingScopeFactory owner)
            {
                _scope = scope;
                _owner = owner;
            }

            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType)
            {
                var service = _scope.ServiceProvider.GetService(serviceType);
                return serviceType == typeof(IIdempotencyStore) && _owner._idempotency is { } wrapIdempotency ? wrapIdempotency((IIdempotencyStore)service!)
                    : serviceType == typeof(IWorkflowRunService) && _owner._runs is { } wrapRuns ? wrapRuns((IWorkflowRunService)service!)
                    : service;
            }

            public void Dispose() => _scope.Dispose();
        }
    }

    /// <summary>CompleteAsync always fails.</summary>
    private sealed class FailingCompleteStore : IIdempotencyStore
    {
        private readonly IIdempotencyStore _inner;

        public FailingCompleteStore(IIdempotencyStore inner) => _inner = inner;

        public Task<IdempotencyReservation> TryReserveAsync(TenantId tenantId, string endpoint, string idempotencyKey, byte[] requestBodyHash, CancellationToken cancellationToken = default) =>
            _inner.TryReserveAsync(tenantId, endpoint, idempotencyKey, requestBodyHash, cancellationToken);

        public Task CompleteAsync(TenantId tenantId, string endpoint, string idempotencyKey, int responseStatusCode, string? responseBodyJson, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("complete failed");

        public Task ReleaseAsync(TenantId tenantId, string endpoint, string idempotencyKey, CancellationToken cancellationToken = default) =>
            _inner.ReleaseAsync(tenantId, endpoint, idempotencyKey, cancellationToken);
    }

    /// <summary>Starts the run for real, then throws (the run row exists).</summary>
    private sealed class ThrowAfterStart : IWorkflowRunService
    {
        private readonly IWorkflowRunService _inner;

        public ThrowAfterStart(IWorkflowRunService inner) => _inner = inner;

        public async Task<RunId> StartRunAsync(StartRunRequest request, TenantId tenantId)
        {
            await _inner.StartRunAsync(request, tenantId);
            throw new TimeoutException("dispatch timed out after the run row was written");
        }

        public Task<RunSummary> GetRunAsync(RunId runId, TenantId tenantId) => _inner.GetRunAsync(runId, tenantId);
    }

    /// <summary>Throws before anything is written.</summary>
    private sealed class ThrowBeforeStart : IWorkflowRunService
    {
        public Task<RunId> StartRunAsync(StartRunRequest request, TenantId tenantId) => throw new TimeoutException("database unavailable");

        public Task<RunSummary> GetRunAsync(RunId runId, TenantId tenantId) => throw new NotSupportedException();
    }
}
