// File: HeldTenant.cs
// Base class for the catalog test classes whose subject is a LIMIT or a WHOLE-TENANT count: the connection test requests (10 a minute per tenant, per user and per connection), the
// spec imports, the relational discover and query-test jobs, the login checks, and the approver lists that follow the tenant's personas. Those limits are counted from tenant rows
// in the database, so they cannot be proved in the shared Test Main tenant where parallel tests (and other test projects) make the same rows. A class that derives from
// SettingsTenantTests holds the fixed Test Settings tenant (and, when it asks for it, Test Isolation as "the other tenant") under their cross-process application locks for
// the length of EACH test (xunit builds a new class instance per test and calls IAsyncLifetime around it): TestTenantHold strips the persona grants and purges workflow rows when it
// is taken, this class also clears the tenant's limit rows (test requests, spec import jobs, relational and query-test jobs, the tenant's own credential scopes, the e-mail intakes a carry-over test arranged), and both are repeated when the test ends, in
// DisposeAsync, so a failing test still releases the lock. Inside such a class the actors use the fixed Test Settings users (HeldUser), whose per-user counts only ever hold
// rows made by the tests that hold the tenant. The durable catalog rows the tests create keep their "tst-" names, so scripts/dev-cleanup-test-data.ps1 removes them.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>A test class whose every test holds Test Settings (and optionally Test Isolation) exclusively.</summary>
public abstract class SettingsTenantTests : IAsyncLifetime
{
    private static readonly string[] LimitRowStatements =
    {
        "DELETE p FROM connectors.RelationalQueryTestPayloads p WHERE p.TenantId = @T;",
        "DELETE FROM connectors.RelationalIntrospectionJobs WHERE TenantId = @T;",
        "DELETE FROM connectors.SpecImportJobs WHERE TenantId = @T;",
        "DELETE FROM connectors.ConnectionTests WHERE TenantId = @T;",
        "DELETE FROM security.TenantCredentialScopes WHERE TenantId = @T;",
        "DELETE FROM intake.Intakes WHERE TenantId = @T;",
    };

    /// <summary>The hold taken for the current test (null until <see cref="InitializeAsync"/> ran).</summary>
    internal TestTenantHold? Hold { get; private set; }

    /// <summary>True makes the hold include Test Isolation, for a test that needs a second tenant with durable rows (the default holds Test Settings only).</summary>
    protected virtual bool WithOther => false;

    /// <summary>Takes the locks and clears the limit rows before the test.</summary>
    /// <returns>A task that completes when the tenant is held and clean.</returns>
    /// <remarks>Steps: 1. Arrange the fixed data and the HttpApi rows. 2. Take the hold (Settings, plus Isolation when <see cref="WithOther"/>). 3. Clear the held tenants' limit rows.</remarks>
    public async Task InitializeAsync()
    {
        await MainTenantAsync();
        Hold = await TestTenantHold.AcquireAsync(WithOther);
        await ClearLimitRowsAsync();
    }

    /// <summary>Clears the limit rows again and releases the locks after the test.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    /// <remarks>Steps: 1. Clear the limit rows (a refusal is ignored: the next holder clears them first). 2. Release the hold, which purges and resets the tenants.</remarks>
    public async Task DisposeAsync()
    {
        if (Hold is null)
        {
            return;
        }

        try
        {
            await ClearLimitRowsAsync();
        }
        finally
        {
            await Hold.DisposeAsync();
        }
    }

    /// <summary>Deletes the held tenants' rows that feed the limits, one statement at a time (a refusal is ignored).</summary>
    /// <returns>A task that completes when every statement ran or was refused.</returns>
    /// <remarks>Steps: 1. For each held tenant (Settings, and Isolation when held) run the delete statements (payloads, jobs, imports, test requests). 2. Ignore a SqlException: a row another row still refers to stays, and the next holder clears it.</remarks>
    protected async Task ClearLimitRowsAsync()
    {
        var tenants = WithOther ? new[] { FixedTestData.TestSettings, FixedTestData.TestIsolation } : new[] { FixedTestData.TestSettings };
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        foreach (var tenant in tenants)
        {
            foreach (var statement in LimitRowStatements)
            {
                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = statement;
                    command.CommandTimeout = 120;
                    command.Parameters.AddWithValue("@T", tenant);
                    await command.ExecuteNonQueryAsync();
                }
                catch (SqlException)
                {
                    // A job that a connection detail row still names stays; the next holder tries again.
                }
            }
        }
    }
}
