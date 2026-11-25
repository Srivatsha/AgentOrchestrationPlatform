// File: BindingFixture.cs
// Arrange helpers of the destination-binding [DB] tests: a throwaway tenant with two users (a maker and a checker), connectors, connection revisions (HTTP, relational, mailbox),
// submissions and activations written with raw SQL on the real test database named by AGENTPLATFORM_TEST_DATABASE. The rows follow the real constraints and triggers of migrations
// 0045, 0052, 0054 and 0059 (a later save of a Draft supersedes its Pending submission; the activator must not be a contributor).

using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>One throwaway tenant with a maker and a checker.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="Maker">The user who authors and submits.</param>
/// <param name="Checker">The second person who activates.</param>
/// <param name="DefinitionId">The tenant's one connector definition.</param>
internal sealed record BindingTenant(Guid TenantId, Guid Maker, Guid Checker, Guid DefinitionId);

/// <summary>Arranges connections and revisions.</summary>
internal static class BindingFixture
{
    /// <summary>Creates a tenant, two users and a definition.</summary>
    /// <returns>The tenant.</returns>
    public static async Task<BindingTenant> NewTenantAsync2()
    {
        var tenant = await NewTenantAsync();
        var maker = await NewUserAsync();
        var checker = await NewUserAsync();
        var definition = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'HttpApi', N'generic', N'Test definition', N'globe', @U);",
            ("@D", definition), ("@T", tenant), ("@K", "d" + definition.ToString("N")[..12]), ("@U", maker));
        return new BindingTenant(tenant, maker, checker, definition);
    }

    /// <summary>Inserts a connection (no revision yet).</summary>
    /// <param name="t">The tenant.</param>
    /// <returns>The connection id.</returns>
    public static async Task<Guid> NewConnectionAsync(BindingTenant t)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", id), ("@T", t.TenantId), ("@D", t.DefinitionId), ("@N", "conn-" + id.ToString("N")), ("@U", t.Maker));
        return id;
    }

    /// <summary>Inserts a Draft revision with a credential pair and a base URL.</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="number">The revision number.</param>
    /// <param name="baseUrl">The base URL.</param>
    /// <param name="targetType">The credential target type.</param>
    /// <param name="scope">The credential scope.</param>
    /// <returns>The revision id.</returns>
    public static async Task<Guid> NewDraftAsync(BindingTenant t, Guid connectionId, int number, string baseUrl, string targetType, string scope)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, @N, N'Draft', @U, @Ty, @S, @A);",
            ("@R", id), ("@C", connectionId), ("@T", t.TenantId), ("@N", number), ("@U", baseUrl), ("@Ty", targetType), ("@S", scope), ("@A", t.Maker));
        return id;
    }

    /// <summary>Gives a Draft revision relational details (server and port).</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The Draft revision.</param>
    /// <param name="server">The server.</param>
    /// <param name="port">The port.</param>
    public static Task AddRelationalDetailsAsync(BindingTenant t, Guid connectionId, Guid revisionId, string server, int port) =>
        ExecAsync(
            "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, @S, @P, N'Lab', N'Mandatory');",
            ("@T", t.TenantId), ("@C", connectionId), ("@R", revisionId), ("@S", server), ("@P", port));

    /// <summary>Gives a Draft revision mailbox details (IMAP).</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The Draft revision.</param>
    /// <param name="server">The IMAP server.</param>
    /// <param name="port">The port.</param>
    public static Task AddMailboxDetailsAsync(BindingTenant t, Guid connectionId, Guid revisionId, string server, int port) =>
        ExecAsync(
            "INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R, N'imap', @S, @P, N'implicitTls');",
            ("@T", t.TenantId), ("@C", connectionId), ("@R", revisionId), ("@S", server), ("@P", port));

    /// <summary>Puts a Draft revision to a second person: inserts the Pending submission.</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The Draft revision.</param>
    /// <param name="secondsAgo">How long ago the submission was made (an explicit SubmittedAt, so "first claim wins" tests never depend on clock resolution); 0 = now.</param>
    public static Task SubmitAsync(BindingTenant t, Guid connectionId, Guid revisionId, int secondsAgo = 0) =>
        ExecAsync(
            "INSERT INTO connectors.ConnectionSubmissions (TenantId, ConnectionId, RevisionId, ManifestSha256, RevisionSha256, SubmittedBy, SubmittedAt) VALUES (@T, @C, @R, REPLICATE('a', 64), REPLICATE('b', 64), @U, DATEADD(SECOND, -@Ago, SYSUTCDATETIME()));",
            ("@T", t.TenantId), ("@C", connectionId), ("@R", revisionId), ("@U", t.Maker), ("@Ago", secondsAgo));

    /// <summary>Puts a Draft revision to a second person at an exact submission time (for tie tests).</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The Draft revision.</param>
    /// <param name="submittedAt">The exact UTC submission time; pass a whole-second value so the parameter's DATETIME rounding cannot change it.</param>
    public static Task SubmitAtAsync(BindingTenant t, Guid connectionId, Guid revisionId, DateTime submittedAt) =>
        ExecAsync(
            "INSERT INTO connectors.ConnectionSubmissions (TenantId, ConnectionId, RevisionId, ManifestSha256, RevisionSha256, SubmittedBy, SubmittedAt) VALUES (@T, @C, @R, REPLICATE('a', 64), REPLICATE('b', 64), @U, @At);",
            ("@T", t.TenantId), ("@C", connectionId), ("@R", revisionId), ("@U", t.Maker), ("@At", submittedAt));

    /// <summary>Withdraws a Draft revision's Pending submission (the maker takes it back).</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="revisionId">The Draft revision.</param>
    public static Task WithdrawAsync(BindingTenant t, Guid revisionId) =>
        ExecAsync(
            "UPDATE connectors.ConnectionSubmissions SET Status = N'Withdrawn', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R AND Status = N'Pending';", ("@U", t.Maker), ("@R", revisionId));

    /// <summary>Archives a connection (as the maker).</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    public static Task ArchiveAsync(BindingTenant t, Guid connectionId) =>
        ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", t.Maker), ("@C", connectionId));

    /// <summary>Creates a connection with one submitted Draft revision carrying relational details.</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="scope">The Relational scope.</param>
    /// <param name="server">The server.</param>
    /// <param name="port">The port.</param>
    /// <returns>Connection id and revision id.</returns>
    public static async Task<(Guid ConnectionId, Guid RevisionId)> SubmittedRelationalDraftAsync(BindingTenant t, string scope, string server, int port)
    {
        var connection = await NewConnectionAsync(t);
        var revision = await NewDraftAsync(t, connection, 1, "https://sql.placeholder.test/", "Relational", scope);
        await AddRelationalDetailsAsync(t, connection, revision, server, port);
        await SubmitAsync(t, connection, revision);
        return (connection, revision);
    }

    /// <summary>Creates a connection with one submitted Draft revision carrying IMAP mailbox details.</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="scope">The Mailbox scope.</param>
    /// <param name="server">The IMAP server.</param>
    /// <param name="port">The port.</param>
    /// <returns>Connection id and revision id.</returns>
    public static async Task<(Guid ConnectionId, Guid RevisionId)> SubmittedMailboxDraftAsync(BindingTenant t, string scope, string server, int port)
    {
        var connection = await NewConnectionAsync(t);
        var revision = await NewDraftAsync(t, connection, 1, "https://mail.placeholder.test/", "Mailbox", scope);
        await AddMailboxDetailsAsync(t, connection, revision, server, port);
        await SubmitAsync(t, connection, revision);
        return (connection, revision);
    }

    /// <summary>Approves a Draft revision as the checker: the revision becomes Active and the connection points at it (the previous Active revision is superseded first).</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The Draft revision.</param>
    public static async Task ApproveAsync(BindingTenant t, Guid connectionId, Guid revisionId)
    {
        await ExecAsync(
            "UPDATE connectors.ConnectionSubmissions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R AND Status = N'Pending';", ("@U", t.Checker), ("@R", revisionId));
        await ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE ConnectionId = @C AND Status = N'Active';", ("@C", connectionId));
        await ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", t.Checker), ("@R", revisionId));
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", revisionId), ("@C", connectionId));
    }

    /// <summary>Creates an Active HTTP connection on a fresh catalog scope or the given one.</summary>
    /// <param name="t">The tenant.</param>
    /// <param name="baseUrl">The base URL.</param>
    /// <param name="scope">The scope; a new catalog scope when null.</param>
    /// <returns>Connection id, revision id and scope.</returns>
    public static async Task<(Guid ConnectionId, Guid RevisionId, string Scope)> ActiveHttpAsync(BindingTenant t, string baseUrl, string? scope = null)
    {
        scope ??= await NewScopeAsync();
        var connection = await NewConnectionAsync(t);
        var revision = await NewDraftAsync(t, connection, 1, baseUrl, "HttpApi", scope);
        await SubmitAsync(t, connection, revision);
        await ApproveAsync(t, connection, revision);
        return (connection, revision, scope);
    }
}
