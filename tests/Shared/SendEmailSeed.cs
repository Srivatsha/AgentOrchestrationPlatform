// File: SendEmailSeed.cs
// Linked into the Credential Broker, Runner and Catalog test projects (build-send-email-step): arranges, by plain SQL inside the SEEDED Dev Tenant (11111111-1111-1111-1111-111111111111) and with the
// seeded users Aaron Author (maker) and Maya Approver (checker), the rows the real readers of the send step read: one project, one Mailbox definition and connection with an ACTIVE revision (IMAP details
// and, when asked, approved SMTP send details), one Credential asset on the connection's own pair, and one project link with a revision of the chosen status and Send permission.
// An Active connection revision can never be deleted (a database guard keeps approved history), so the connection, its definition, revision and login asset are FIXED rows: one per variant (sending on
// or off, SMTP host and port), found by a deterministic id and created once under an application lock, never again. The project and the link rows are per test and removed by DisposeAsync.
// It creates no tenant, user or database.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.TestShared;

/// <summary>The rows of one sendable (or not) mailbox connection and its project link.</summary>
internal sealed class SendEmailSeed : IAsyncDisposable
{
    /// <summary>The seeded Dev Tenant.</summary>
    public static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Aaron Author, the seeded maker.</summary>
    public static readonly Guid MakerId = Guid.Parse("22222222-2222-2222-2222-222222222303");

    /// <summary>Maya Approver, the seeded checker.</summary>
    public static readonly Guid CheckerId = Guid.Parse("22222222-2222-2222-2222-222222222304");

    private readonly string _connectionString;

    /// <summary>Creates the seed (use CreateAsync).</summary>
    /// <param name="connectionString">The connection string.</param>
    private SendEmailSeed(string connectionString) => _connectionString = connectionString;

    /// <summary>The project (new for every seed).</summary>
    public Guid ProjectId { get; private set; }

    /// <summary>The definition (fixed per variant).</summary>
    public Guid DefinitionId { get; private set; }

    /// <summary>The connection (fixed per variant).</summary>
    public Guid ConnectionId { get; private set; }

    /// <summary>The Active revision (fixed per variant).</summary>
    public Guid RevisionId { get; private set; }

    /// <summary>The credential scope name of the connection's own pair.</summary>
    public string ScopeName { get; private set; } = string.Empty;

    /// <summary>The connection's name.</summary>
    public string ConnectionName { get; private set; } = string.Empty;

    /// <summary>The Credential asset on the pair (fixed per variant).</summary>
    public Guid AssetId { get; private set; }

    /// <summary>The link, or null when none was seeded.</summary>
    public Guid? LinkId { get; private set; }

    /// <summary>The link revision, or null.</summary>
    public Guid? LinkRevisionId { get; private set; }

    /// <summary>Creates the per-test rows and, once ever, the fixed connection rows of the variant.</summary>
    /// <param name="connectionString">The test database connection string.</param>
    /// <param name="sendEnabled">True when the Active revision has approved SMTP send details.</param>
    /// <param name="linkStatus">Approved or Pending for a link revision; null for no link.</param>
    /// <param name="allowSend">The link revision's Send permission.</param>
    /// <param name="smtpServer">The approved SMTP server.</param>
    /// <param name="smtpPort">The approved SMTP port.</param>
    /// <returns>The seed.</returns>
    public static async Task<SendEmailSeed> CreateAsync(string connectionString, bool sendEnabled = true, string? linkStatus = "Approved", bool allowSend = true, string smtpServer = "smtp.corp.example", int smtpPort = 587)
    {
        var variant = $"{sendEnabled}|{smtpServer}|{smtpPort}";
        var seed = new SendEmailSeed(connectionString)
        {
            ProjectId = Guid.NewGuid(),
            DefinitionId = Derive("definition|" + variant),
            ConnectionId = Derive("connection|" + variant),
            RevisionId = Derive("revision|" + variant),
            AssetId = Derive("asset|" + variant),
        };
        var tag = seed.ConnectionId.ToString("N");
        seed.ScopeName = "se" + tag[..10];
        seed.ConnectionName = "send-it-fixed-" + tag[..12];
        await seed.EnsureFixedRowsAsync(sendEnabled, smtpServer, smtpPort, tag);
        await seed.ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", seed.ProjectId), ("@T", TenantId), ("@N", "send-it-" + seed.ProjectId.ToString("N")), ("@U", MakerId));
        if (linkStatus is not null)
        {
            seed.LinkId = Guid.NewGuid();
            seed.LinkRevisionId = Guid.NewGuid();
            await seed.ExecAsync(
                "INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
                ("@L", seed.LinkId), ("@T", TenantId), ("@C", seed.ConnectionId), ("@P", seed.ProjectId), ("@U", MakerId));
            await seed.ExecAsync(
                "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy, AllowSend) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, N'Mailbox', @S, N'All', @U, @Send);",
                ("@R", seed.LinkRevisionId), ("@L", seed.LinkId), ("@T", TenantId), ("@A", seed.AssetId), ("@S", seed.ScopeName), ("@U", MakerId), ("@Send", allowSend));
            if (linkStatus == "Approved")
            {
                await seed.ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @D, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@D", CheckerId), ("@R", seed.LinkRevisionId));
                await seed.ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L AND ApprovedRevisionId IS NULL;", ("@R", seed.LinkRevisionId), ("@L", seed.LinkId));
            }
        }

        return seed;
    }

    /// <summary>Removes the per-test rows (the link rows of the fixed connection and the project), best effort. The fixed connection rows stay: approved history cannot be deleted.</summary>
    public async ValueTask DisposeAsync()
    {
        string[] statements =
        {
            "UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = NULL WHERE ProjectId = @P;",
            "DELETE FROM connectors.ProjectConnectionLinkOperations WHERE RevisionId IN (SELECT r.RevisionId FROM connectors.ProjectConnectionLinkRevisions r JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId WHERE l.ProjectId = @P);",
            "DELETE FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId IN (SELECT LinkId FROM connectors.ProjectConnectionLinks WHERE ProjectId = @P);",
            "DELETE FROM connectors.ProjectConnectionLinks WHERE ProjectId = @P;",
            "DELETE FROM projects.Projects WHERE ProjectId = @P;",
        };
        foreach (var statement in statements)
        {
            try
            {
                await ExecAsync(statement, ("@P", ProjectId));
            }
            catch (SqlException)
            {
                // a guard refused the delete: the uniquely named rows stay, harmless
            }
        }
    }

    /// <summary>Runs one statement with the named parameters that it uses.</summary>
    public async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        await RunAsync(connection, sql, parameters);
    }

    /// <summary>A stable GUID from a text key.</summary>
    private static Guid Derive(string key) => new(MD5.HashData(Encoding.UTF8.GetBytes("send-it|" + key)));

    /// <summary>Creates the fixed connection rows once, under an application lock so parallel test classes cannot both create them.</summary>
    private async Task EnsureFixedRowsAsync(bool sendEnabled, string smtpServer, int smtpPort, string tag)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
        var resource = "send-it-seed-" + tag;
        await RunAsync(connection, "DECLARE @R INT; EXEC @R = sp_getapplock @Resource = @Name, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 120000; IF @R < 0 THROW 50000, 'could not take the seed lock', 1;", ("@Name", resource));
        try
        {
            await using var check = connection.CreateCommand();
            check.CommandText = "SELECT COUNT(*) FROM connectors.Connections WHERE ConnectionId = @C;";
            check.Parameters.AddWithValue("@C", ConnectionId);
            if (Convert.ToInt32(await check.ExecuteScalarAsync()) > 0)
            {
                return;
            }

            await RunAsync(
                connection,
                "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Mailbox', N'imap', N'Send test definition', N'mail', @U);",
                ("@D", DefinitionId), ("@T", TenantId), ("@K", "d" + tag[..12]), ("@U", MakerId));
            await RunAsync(connection, "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);", ("@C", ConnectionId), ("@T", TenantId), ("@D", DefinitionId), ("@N", ConnectionName), ("@U", MakerId));
            await RunAsync(
                connection,
                "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'mailbox:details', N'Mailbox', @S, @A);",
                ("@R", RevisionId), ("@C", ConnectionId), ("@T", TenantId), ("@S", ScopeName), ("@A", MakerId));
            await RunAsync(
                connection,
                "INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode, SendEnabled, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress) VALUES (@T, @C, @R, N'imap', N'imap.corp.example', 993, N'implicitTls', @E, @SS, @SP, @Sec, @From);",
                ("@T", TenantId), ("@C", ConnectionId), ("@R", RevisionId), ("@E", sendEnabled), ("@SS", sendEnabled ? smtpServer : null), ("@SP", sendEnabled ? smtpPort : null), ("@Sec", sendEnabled ? "startTls" : null), ("@From", sendEnabled ? "ap-robot@corp.example" : null));
            await RunAsync(connection, "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", CheckerId), ("@R", RevisionId));
            await RunAsync(connection, "UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", RevisionId), ("@C", ConnectionId));
            await RunAsync(
                connection,
                "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CreatedAt) VALUES (@I, @T, NULL, @N, 5, N'Mailbox', @S, SYSUTCDATETIME());",
                ("@I", AssetId), ("@T", TenantId), ("@N", "login-" + ConnectionName), ("@S", ScopeName));
        }
        finally
        {
            await RunAsync(connection, "EXEC sp_releaseapplock @Resource = @Name, @LockOwner = 'Session';", ("@Name", resource));
        }
    }

    /// <summary>Runs one statement on an open connection, adding only the parameters the statement uses.</summary>
    private static async Task RunAsync(SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            if (sql.Contains(name, StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }
        }

        await command.ExecuteNonQueryAsync();
    }
}
