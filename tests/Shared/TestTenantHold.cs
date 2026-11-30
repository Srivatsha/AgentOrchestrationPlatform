// File: TestTenantHold.cs
// A test fixture's exclusive hold on the Test Settings tenant (and, when asked, the Test Isolation tenant as "the other tenant"), for tests that grant or
// need whole-tenant personas, approvals, runs or workflows (queue step 16, owner 2026-11-29). It takes the cross-process locks of FixedTestData.LockAsync
// (always Settings first, then Isolation, released in the opposite order), strips every persona grant of the held tenants so the test starts with plain
// members and grants exactly the personas it needs, hands out the tenants' fixed users one at a time (NextUser), and on release purges the workflow, run and
// approval rows the test left (LockedTenantPurge) before the lock's own reset restores projects, memberships, quotas, settings and persona grants.
// The tests that use it keep their own helper names (SeedTenantAsync, SeedUserAsync, GrantRoleAsync) as thin wrappers over this class; no test inserts a
// tenant, user or role through it. Shared by every test project that links it together with FixedTestData.cs, FixedTestData.sql, LockedTenantPurge.cs and TestDatabase.cs.

using System.Collections.Concurrent;

using Microsoft.Data.SqlClient;

/// <summary>An exclusive hold on Test Settings (and optionally Test Isolation) for one fixture or test.</summary>
internal sealed class TestTenantHold : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<Guid, TestTenantHold> Holds = new();

    private static readonly Guid[] SettingsPool =
    {
        FixedTestData.Users.SettingsApprover, FixedTestData.Users.SettingsMakerChecker, FixedTestData.Users.SettingsViewer, FixedTestData.Users.SettingsAdmin,
        FixedTestData.Users.SettingsAuthor, FixedTestData.Users.SettingsProjectOwner, FixedTestData.Users.SettingsOperator, FixedTestData.Users.SettingsNoAccess,
    };

    private static readonly Guid[] IsolationPool = { FixedTestData.Users.IsolationAdmin, FixedTestData.Users.IsolationAuthor, FixedTestData.Users.IsolationProjectOwner };

    private readonly FixedTestData.LockScope _settings;

    private readonly FixedTestData.LockScope? _isolation;

    private int _settingsNext;

    private int _isolationNext;

    private TestTenantHold(FixedTestData.LockScope settings, FixedTestData.LockScope? isolation)
    {
        _settings = settings;
        _isolation = isolation;
    }

    /// <summary>The held Test Settings tenant (the test's main tenant).</summary>
    public Guid Main => FixedTestData.TestSettings;

    /// <summary>The held Test Isolation tenant (the test's other tenant); only valid when the hold was acquired with it.</summary>
    public Guid Other => _isolation is null ? throw new InvalidOperationException("This hold was acquired without the Test Isolation tenant.") : FixedTestData.TestIsolation;

    /// <summary>Takes the locks, strips the persona grants and clears what a crashed holder left.</summary>
    /// <param name="withOther">True to hold Test Isolation too (a second tenant).</param>
    /// <returns>The hold; dispose it (await using, or in DisposeAsync of the fixture) when done.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the Test Settings lock (5-minute default is raised to 30 minutes: many fixtures share this tenant).
    /// 2. When asked, take the Test Isolation lock.
    /// 3. Remove every persona grant of the held tenants and purge their workflow, run and approval rows.
    /// 4. Register the hold per tenant so the wrappers can find it; a failure releases what was taken.
    /// </remarks>
    public static async Task<TestTenantHold> AcquireAsync(bool withOther = false)
    {
        var timeout = TimeSpan.FromMinutes(30);
        var settings = await FixedTestData.LockAsync(FixedTestData.TestSettings, timeout: timeout).ConfigureAwait(false);
        FixedTestData.LockScope? isolation = null;
        try
        {
            if (withOther)
            {
                isolation = await FixedTestData.LockAsync(FixedTestData.TestIsolation, timeout: timeout).ConfigureAwait(false);
            }

            await settings.RevokeAllPersonasAsync().ConfigureAwait(false);
            await LockedTenantPurge.PurgeAsync(FixedTestData.TestSettings).ConfigureAwait(false);
            if (isolation is not null)
            {
                await isolation.RevokeAllPersonasAsync().ConfigureAwait(false);
                await LockedTenantPurge.PurgeAsync(FixedTestData.TestIsolation).ConfigureAwait(false);
            }

            var hold = new TestTenantHold(settings, isolation);
            Holds[FixedTestData.TestSettings] = hold;
            if (isolation is not null)
            {
                Holds[FixedTestData.TestIsolation] = hold;
            }

            return hold;
        }
        catch
        {
            var refused = LockedTenantPurge.TakeFailures();
            if (refused.Length > 0)
            {
                System.Diagnostics.Trace.TraceWarning("Tenant hold failed with purge statements refused: " + string.Join(" | ", refused));
            }

            if (isolation is not null)
            {
                await isolation.DisposeAsync().ConfigureAwait(false);
            }

            await settings.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Finds the hold that owns a tenant in this process.</summary>
    /// <param name="tenantId">Test Settings or Test Isolation.</param>
    /// <returns>The hold.</returns>
    /// <exception cref="InvalidOperationException">No hold exists for the tenant (the test forgot to acquire one).</exception>
    public static TestTenantHold For(Guid tenantId) =>
        Holds.TryGetValue(tenantId, out var hold) ? hold : throw new InvalidOperationException($"No TestTenantHold is held for tenant {tenantId}: acquire one first.");

    /// <summary>Hands out the next unused fixed user of a held tenant (a plain member: its persona grants were stripped).</summary>
    /// <param name="tenantId">The held tenant.</param>
    /// <returns>The user id.</returns>
    /// <exception cref="InvalidOperationException">The tenant's fixed users are all in use by this hold.</exception>
    public Guid NextUser(Guid tenantId)
    {
        lock (this)
        {
            if (tenantId == FixedTestData.TestSettings)
            {
                return _settingsNext < SettingsPool.Length ? SettingsPool[_settingsNext++] : throw new InvalidOperationException("All Test Settings users are in use.");
            }

            if (tenantId == FixedTestData.TestIsolation && _isolation is not null)
            {
                return _isolationNext < IsolationPool.Length ? IsolationPool[_isolationNext++] : throw new InvalidOperationException("All Test Isolation users are in use.");
            }

            throw new InvalidOperationException($"Tenant {tenantId} is not held.");
        }
    }

    /// <summary>Grants a persona to a fixed user of a held tenant (inserts the grant if it is missing; the lock's reset removes it at release).</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="tenantId">The held tenant.</param>
    /// <param name="userId">A fixed user of that tenant.</param>
    /// <param name="roleName">The persona name (tenancy.Roles.Name); looked up by name, never by id.</param>
    /// <returns>A task that completes when the grant exists.</returns>
    /// <remarks>Steps: 1. Refuse a tenant that is not held. 2. Insert the grant for the role found by name unless the user already holds it.</remarks>
    public static async Task GrantAsync(SqlConnection connection, Guid tenantId, Guid userId, string roleName)
    {
        _ = For(tenantId);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId)
            SELECT @TenantId, @UserId, r.RoleId FROM tenancy.Roles r
            WHERE r.Name = @RoleName AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUserRoles x WHERE x.TenantId = @TenantId AND x.UserId = @UserId AND x.RoleId = r.RoleId);";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@UserId", userId);
        command.Parameters.AddWithValue("@RoleName", roleName);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>Purges the held tenants' rows, then releases the locks (whose reset restores the fixed state).</summary>
    /// <returns>A task that completes when both locks are released.</returns>
    /// <remarks>Steps: 1. Forget the hold. 2. Purge workflow, run and approval rows of each held tenant. 3. Release Isolation, then Settings (each reset runs again).</remarks>
    public async ValueTask DisposeAsync()
    {
        Holds.TryRemove(new KeyValuePair<Guid, TestTenantHold>(FixedTestData.TestSettings, this));
        Holds.TryRemove(new KeyValuePair<Guid, TestTenantHold>(FixedTestData.TestIsolation, this));
        try
        {
            if (_isolation is not null)
            {
                await LockedTenantPurge.PurgeAsync(FixedTestData.TestIsolation).ConfigureAwait(false);
            }

            await LockedTenantPurge.PurgeAsync(FixedTestData.TestSettings).ConfigureAwait(false);
        }
        finally
        {
            var refused = LockedTenantPurge.TakeFailures();
            if (refused.Length > 0)
            {
                System.Diagnostics.Trace.TraceWarning("Tenant hold released with purge statements refused: " + string.Join(" | ", refused));
            }

            try
            {
                if (_isolation is not null)
                {
                    await _isolation.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await _settings.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
