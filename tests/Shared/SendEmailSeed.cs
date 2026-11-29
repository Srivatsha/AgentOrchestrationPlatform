// File: SendEmailSeed.cs
// Linked into the Credential Broker and the Runner test projects (build-send-email-step): arranges, by plain SQL inside the SEEDED Dev Tenant (11111111-1111-1111-1111-111111111111) and with the seeded
// users Aaron Author (maker) and Maya Approver (checker), the rows the real readers of the send step read: one project, one Mailbox definition and connection with an ACTIVE revision (IMAP details and,
// when asked, approved SMTP send details), one Credential asset on the connection's own pair, and one project link with a revision of the chosen status and Send permission. Every row is named
// uniquely and removed by DisposeAsync (a row a guard refuses to delete is left, harmless, and swept by the dev cleanup script). It creates no tenant, user or database.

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

    private SendEmailSeed(string connectionString) => _connectionString = connectionString;

    /// <summary>The project.</summary>
    public Guid ProjectId { get; private set; }

    /// <summary>The definition.</summary>
    public Guid DefinitionId { get; private set; }

    /// <summary>The connection.</summary>
    public Guid ConnectionId { get; private set; }

    /// <summary>The Active revision.</summary>
    public Guid RevisionId { get; private set; }

    /// <summary>The credential scope name of the connection's own pair.</summary>
    public string ScopeName { get; private set; } = string.Empty;

    /// <summary>The connection's name.</summary>
    public string ConnectionName { get; private set; } = string.Empty;

    /// <summary>The Credential asset on the pair.</summary>
    public Guid AssetId { get; private set; }

    /// <summary>The link, or null when none was seeded.</summary>
    public Guid? LinkId { get; private set; }

    /// <summary>The link revision, or null.</summary>
    public Guid? LinkRevisionId { get; private set; }

    /// <summary>Creates the rows.</summary>
    /// <param name="connectionString">The test database connection string.</param>
    /// <param name="sendEnabled">True when the Active revision has approved SMTP send details.</param>
    /// <param name="linkStatus">Approved or Pending for a link revision; null for no link.</param>
    /// <param name="allowSend">The link revision's Send permission.</param>
    /// <param name="smtpServer">The approved SMTP server.</param>
    /// <param name="smtpPort">The approved SMTP port.</param>
    /// <returns>The seed.</returns>
    public static async Task<SendEmailSeed> CreateAsync(string connectionString, bool sendEnabled = true, string? linkStatus = "Approved", bool allowSend = true, string smtpServer = "smtp.corp.example", int smtpPort = 587)
    {
        var seed = new SendEmailSeed(connectionString)
        {
            ProjectId = Guid.NewGuid(),
            DefinitionId = Guid.NewGuid(),
            ConnectionId = Guid.NewGuid(),
            RevisionId = Guid.NewGuid(),
            AssetId = Guid.NewGuid(),
        };
        var tag = seed.ConnectionId.ToString("N");
        seed.ScopeName = "se" + tag[..10];
        seed.ConnectionName = "send-it-" + tag;
        await seed.ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", seed.ProjectId), ("@T", TenantId), ("@N", "send-it-" + tag), ("@U", MakerId));
        await seed.ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'Mailbox', N'imap', N'Send test definition', N'mail', @U);",
            ("@D", seed.DefinitionId), ("@T", TenantId), ("@K", "d" + tag[..12]), ("@U", MakerId));
        await seed.ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);", ("@C", seed.ConnectionId), ("@T", TenantId), ("@D", seed.DefinitionId), ("@N", seed.ConnectionName), ("@U", MakerId));
        await seed.ExecAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'mailbox:details', N'Mailbox', @S, @A);",
            ("@R", seed.RevisionId), ("@C", seed.ConnectionId), ("@T", TenantId), ("@S", seed.ScopeName), ("@A", MakerId));
        await seed.ExecAsync(
            "INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode, SendEnabled, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress) VALUES (@T, @C, @R, N'imap', N'imap.corp.example', 993, N'implicitTls', @E, @SS, @SP, @Sec, @From);",
            ("@T", TenantId), ("@C", seed.ConnectionId), ("@R", seed.RevisionId), ("@E", sendEnabled), ("@SS", sendEnabled ? smtpServer : null), ("@SP", sendEnabled ? smtpPort : null), ("@Sec", sendEnabled ? "startTls" : null), ("@From", sendEnabled ? "ap-robot@corp.example" : null));
        await seed.ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", CheckerId), ("@R", seed.RevisionId));
        await seed.ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", seed.RevisionId), ("@C", seed.ConnectionId));
        await seed.ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CreatedAt) VALUES (@I, @T, NULL, @N, 5, N'Mailbox', @S, SYSUTCDATETIME());",
            ("@I", seed.AssetId), ("@T", TenantId), ("@N", "login-" + tag), ("@S", seed.ScopeName));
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

    /// <summary>Removes every row this seed created, best effort.</summary>
    public async ValueTask DisposeAsync()
    {
        string[] statements =
        {
            "UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = NULL WHERE ConnectionId = @C;",
            "DELETE FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId IN (SELECT LinkId FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C);",
            "DELETE FROM connectors.ProjectConnectionLinks WHERE ConnectionId = @C;",
            "DELETE FROM assets.Assets WHERE AssetId = @A;",
            "UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;",
            "DELETE FROM connectors.MailboxConnectionDetails WHERE ConnectionId = @C;",
            "DELETE FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;",
            "DELETE FROM connectors.Connections WHERE ConnectionId = @C;",
            "DELETE FROM connectors.ConnectorDefinitions WHERE DefinitionId = @D;",
            "DELETE FROM projects.Projects WHERE ProjectId = @P;",
        };
        foreach (var statement in statements)
        {
            try
            {
                await ExecAsync(statement, ("@C", ConnectionId), ("@A", AssetId), ("@D", DefinitionId), ("@P", ProjectId));
            }
            catch (SqlException)
            {
                // a guard refused the delete: the unique rows stay, named send-it-*, harmless
            }
        }
    }

    /// <summary>Runs one statement with the named parameters that it uses.</summary>
    public async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();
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
