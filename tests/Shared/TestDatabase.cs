// File: TestDatabase.cs
// The one place the integration tests learn which database to use. Every test project that touches the
// real SQL Server links this file (see its csproj) instead of writing the database name in code.
// The database name comes from the AGENTPLATFORM_TEST_DATABASE environment variable, so a build chunk can run
// the whole suite against its own database without editing a single file.
// Updated 2026-11-11 (owner decision): there is no default. An unset variable, or one naming the shared
// development database AgentPlatformDev, stops the tests with a message instead. Test runs that silently fell
// back to AgentPlatformDev had filled it with about 4,000 test tenants.
// The value is allowlisted (letters, digits, underscore) because it is placed into a connection string.

using System.Text.RegularExpressions;

/// <summary>Resolves the SQL Server database the integration tests run against.</summary>
internal static class TestDatabase
{
    /// <summary>The environment variable that names the test database.</summary>
    public const string EnvironmentVariable = "AGENTPLATFORM_TEST_DATABASE";

    /// <summary>The shared development database the owner's running services use; tests must never run against it.</summary>
    private const string SharedDevelopmentDatabase = "AgentPlatformDev";

    /// <summary>The database name in force for this test run.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the environment variable.
    /// 2. When it is unset or blank, stop with a message saying how to set it.
    /// 3. Require letters, digits and underscores only (it goes into a connection string).
    /// 4. Refuse the shared development database, then use the name.
    /// </remarks>
    public static string Name { get; } = Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>Builds the Windows-authentication connection string for the local .\SRI instance and the test database.</summary>
    /// <param name="extraSettings">Optional extra connection-string settings, each ending with a semicolon.</param>
    /// <returns>The connection string.</returns>
    /// <remarks>
    /// The default connect timeout is 60 seconds, not SqlClient's 15: several suites run in parallel against the one shared test
    /// database (and other branches' agents use it too), and a connection attempt queued behind that load used to fail with
    /// "connection timeout" although the database was healthy. A caller that wants a short timeout still wins, because the
    /// later keyword in a connection string overrides the earlier one.
    /// </remarks>
    public static string ConnectionString(string extraSettings = "") =>
        $@"Server=.\SRI;Database={Name};Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=60;{extraSettings}";

    /// <summary>Points a web host under test at the test database through environment variables.</summary>
    /// <param name="connectionStringNames">The ConnectionStrings entries the host reads, such as "Gateway".</param>
    /// <remarks>
    /// Steps:
    /// 1. Build the test connection string once.
    /// 2. For each name, set the ConnectionStrings__name environment variable, which the host's configuration reads after its
    ///    appsettings files (so it overrides the Development file that names the shared database).
    /// </remarks>
    public static void ExportToHostEnvironment(params string[] connectionStringNames)
    {
        // Every host started this way writes audit rows to the one shared chain of the shared test database, together with the other
        // suites and branches running against it. A writer waits for the chain lock (sp_getapplock) for Audit:ChainLockTimeoutMs, 10 s by
        // default, and under that concurrent load a wait longer than 10 s turned into a 503 audit_unavailable in tests whose subject was
        // something else. 25 s is the most that is useful: the store's SQL command timeout is 30 s, so a longer lock wait could not be reached.
        // This is test host configuration only; production keeps its own value.
        Environment.SetEnvironmentVariable("Audit__ChainLockTimeoutMs", "25000");
        var connectionString = ConnectionString();
        foreach (var name in connectionStringNames)
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__" + name, connectionString);
        }
    }

    /// <summary>Validates and returns the configured database name.</summary>
    /// <param name="configured">The raw environment value.</param>
    /// <returns>The database name to use.</returns>
    /// <exception cref="InvalidOperationException">The variable is unset, malformed, or names the shared development database.</exception>
    private static string Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                $"Set {EnvironmentVariable} to a test database before running integration tests, for example " +
                $"$env:{EnvironmentVariable}='AgentPlatformTest' (PowerShell) or export {EnvironmentVariable}=AgentPlatformTest (bash). " +
                $"Tests never run against {SharedDevelopmentDatabase}. See docs/local-development.md.");
        }

        var name = configured.Trim();
        if (!Regex.IsMatch(name, "^[A-Za-z0-9_]{1,128}$"))
        {
            throw new InvalidOperationException($"{EnvironmentVariable} must be a database name of letters, digits and underscores.");
        }

        if (name.Equals(SharedDevelopmentDatabase, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{SharedDevelopmentDatabase} is the shared development database used by the running services. " +
                $"Point {EnvironmentVariable} at a test database such as AgentPlatformTest.");
        }

        return name;
    }
}
