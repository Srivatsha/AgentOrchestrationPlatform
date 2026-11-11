// File: TestDatabase.cs
// The one place the integration tests learn which database to use. Every test project that touches the
// real SQL Server links this file (see its csproj) instead of writing the database name in code.
// The database name comes from the AGENTPLATFORM_TEST_DATABASE environment variable and falls back to
// the shared development database only when the variable is unset or empty, so a build chunk can run
// the whole suite against its own database without editing a single file.
// The value is allowlisted (letters, digits, underscore) because it is placed into a connection string.

using System.Text.RegularExpressions;

/// <summary>Resolves the SQL Server database the integration tests run against.</summary>
internal static class TestDatabase
{
    /// <summary>The environment variable that names the test database.</summary>
    public const string EnvironmentVariable = "AGENTPLATFORM_TEST_DATABASE";

    /// <summary>The per-project default, used only when the variable is unset or empty.</summary>
    private const string DefaultName = "AgentPlatformDev";

    /// <summary>The database name in force for this test run.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the environment variable.
    /// 2. When it is unset or blank, use the default.
    /// 3. Otherwise require letters, digits and underscores only (it goes into a connection string) and use it.
    /// </remarks>
    public static string Name { get; } = Resolve(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>Builds the Windows-authentication connection string for the local .\SRI instance and the test database.</summary>
    /// <param name="extraSettings">Optional extra connection-string settings, each ending with a semicolon.</param>
    /// <returns>The connection string.</returns>
    public static string ConnectionString(string extraSettings = "") =>
        $@"Server=.\SRI;Database={Name};Trusted_Connection=True;TrustServerCertificate=True;{extraSettings}";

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
        var connectionString = ConnectionString();
        foreach (var name in connectionStringNames)
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__" + name, connectionString);
        }
    }

    /// <summary>Validates and returns the configured database name, or the default.</summary>
    /// <param name="configured">The raw environment value.</param>
    /// <returns>The database name to use.</returns>
    private static string Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return DefaultName;
        }

        var name = configured.Trim();
        if (!Regex.IsMatch(name, "^[A-Za-z0-9_]{1,128}$"))
        {
            throw new InvalidOperationException($"{EnvironmentVariable} must be a database name of letters, digits and underscores.");
        }

        return name;
    }
}
