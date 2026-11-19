// File: PlatformSeed.cs
// Creates REAL rows in the platform TEST database (AGENTPLATFORM_TEST_DATABASE, never the shared development database) for the details-reader and job-store tests:
// a tenant, two users (an author and a different activator, because the framework forbids self-activation, C18), a Relational connector definition, a connection, a Draft
// revision with its details row, and the framework's own activation steps (supersede, activate, move the Active pointer) in the order SqlConnectionStore documents.
// Every statement uses typed parameters. Rows are left in the test database like the other integration tests leave theirs (Active revisions cannot be deleted by design).

using System.Data;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Ids of one seeded connection.</summary>
internal sealed class SeededConnection
{
    /// <summary>The tenant.</summary>
    public Guid TenantId { get; init; }

    /// <summary>The author of every revision.</summary>
    public Guid Author { get; init; }

    /// <summary>The user who activates (different from the author).</summary>
    public Guid Activator { get; init; }

    /// <summary>The definition.</summary>
    public Guid DefinitionId { get; init; }

    /// <summary>The connection.</summary>
    public Guid ConnectionId { get; init; }
}

/// <summary>Seeds and manipulates platform rows for the live tests.</summary>
internal static class PlatformSeed
{
    /// <summary>The platform test database connection string (Windows authentication).</summary>
    public static string ConnectionString => TestDatabase.ConnectionString();

    /// <summary>Runs a statement on the platform test database.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Typed parameters.</param>
    /// <returns>A task.</returns>
    public static async Task ExecAsync(string sql, params SqlParameter[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a scalar query on the platform test database.</summary>
    /// <param name="sql">The query.</param>
    /// <param name="parameters">Typed parameters.</param>
    /// <returns>The value as a long (0 for null).</returns>
    public static async Task<long> ScalarAsync(string sql, params SqlParameter[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? 0 : Convert.ToInt64(value);
    }

    /// <summary>Creates a tenant, two users, a Relational definition and a connection (no revision yet).</summary>
    /// <returns>The ids.</returns>
    public static async Task<SeededConnection> CreateConnectionAsync()
    {
        var tenant = Guid.NewGuid();
        var author = Guid.NewGuid();
        var activator = Guid.NewGuid();
        var definition = Guid.NewGuid();
        var connection = Guid.NewGuid();
        await ExecAsync(
            @"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @TN, 'US');
              INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@A, @AE, @AS, 'Relational Test Author');
              INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@B, @BE, @BS, 'Relational Test Activator');
              INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Relational', N'SqlServer', N'Relational test', N'database', @A);
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @CN, @A);",
            LiveSql.Guid("@T", tenant), LiveSql.Text("@TN", "RelationalEngineTests " + tenant.ToString("N")), LiveSql.Guid("@A", author), LiveSql.Text("@AE", author.ToString("N") + "@relational.tests.local"),
            LiveSql.Text("@AS", "relational-test-" + author.ToString("N")), LiveSql.Guid("@B", activator), LiveSql.Text("@BE", activator.ToString("N") + "@relational.tests.local"),
            LiveSql.Text("@BS", "relational-test-" + activator.ToString("N")), LiveSql.Guid("@D", definition), LiveSql.Text("@K", "rel-" + definition.ToString("N")[..12]),
            LiveSql.Guid("@C", connection), LiveSql.Text("@CN", "conn-" + connection.ToString("N")[..12]));
        return new SeededConnection { TenantId = tenant, Author = author, Activator = activator, DefinitionId = definition, ConnectionId = connection };
    }

    /// <summary>Inserts a Draft revision of the connection, optionally with its details row.</summary>
    /// <param name="seed">The connection ids.</param>
    /// <param name="number">The revision number (1, 2, ...).</param>
    /// <param name="details">The details to store, or null for a revision without details.</param>
    /// <returns>The revision id.</returns>
    public static async Task<Guid> AddDraftRevisionAsync(SeededConnection seed, int number, ConnectionDetails? details)
    {
        var revision = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, BaseUrl, AuthoredBy) VALUES (@R, @C, @T, @N, N'relational:details', @A);",
            LiveSql.Guid("@R", revision), LiveSql.Guid("@C", seed.ConnectionId), LiveSql.Guid("@T", seed.TenantId), new SqlParameter("@N", SqlDbType.Int) { Value = number }, LiveSql.Guid("@A", seed.Author));
        if (details is not null)
        {
            await InsertDetailsAsync(seed, revision, details);
        }

        return revision;
    }

    /// <summary>Inserts a details row.</summary>
    /// <param name="seed">The connection ids.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="details">The details.</param>
    /// <returns>A task.</returns>
    public static Task InsertDetailsAsync(SeededConnection seed, Guid revisionId, ConnectionDetails details) =>
        ExecAsync(
            "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode, TrustServerCertificate, ReadIntent) VALUES (@T, @C, @R, @S, @P, @D, @E, @X, @I);",
            LiveSql.Guid("@T", seed.TenantId), LiveSql.Guid("@C", seed.ConnectionId), LiveSql.Guid("@R", revisionId), LiveSql.Text("@S", details.Server),
            new SqlParameter("@P", SqlDbType.Int) { Value = details.Port }, LiveSql.Text("@D", details.Database), LiveSql.Text("@E", details.Encrypt.ToString()),
            new SqlParameter("@X", SqlDbType.Bit) { Value = details.TrustServerCertificate }, new SqlParameter("@I", SqlDbType.Bit) { Value = details.ReadIntent });

    /// <summary>Activates a Draft revision by the activator (a different user than the author) and moves the connection's Active pointer to it.</summary>
    /// <param name="seed">The connection ids.</param>
    /// <param name="revisionId">The revision to activate.</param>
    /// <returns>A task.</returns>
    public static Task ActivateAsync(SeededConnection seed, Guid revisionId) =>
        ExecAsync(
            @"UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;
              UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;",
            LiveSql.Guid("@B", seed.Activator), LiveSql.Guid("@R", revisionId), LiveSql.Guid("@C", seed.ConnectionId));

    /// <summary>Marks the Active revision Superseded (the first step when a newer revision takes over).</summary>
    /// <param name="revisionId">The revision.</param>
    /// <returns>A task.</returns>
    public static Task SupersedeAsync(Guid revisionId) =>
        ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @R;", LiveSql.Guid("@R", revisionId));

    /// <summary>Creates a connection with one Active revision and its details.</summary>
    /// <param name="details">The details.</param>
    /// <returns>The seed and the Active revision id.</returns>
    public static async Task<(SeededConnection Seed, Guid RevisionId)> CreateActiveAsync(ConnectionDetails details)
    {
        var seed = await CreateConnectionAsync();
        var revision = await AddDraftRevisionAsync(seed, 1, details);
        await ActivateAsync(seed, revision);
        return (seed, revision);
    }
}
