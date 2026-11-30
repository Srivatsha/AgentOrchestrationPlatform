// File: ConnectorConnectionSqlTests.cs
// Proves at SQL level (plain statements, no service) the connection rules of migration 0045:
//   C18 revisions: Draft -> Active needs a different user, Active/Superseded/Discarded rows are immutable, status moves only
//       by the allowed edges, the Active pointer names an Active revision of the same connection, one Draft and one Active
//       per connection, activation in one transaction moves the pointer
//   C34 MaxRecordsPerCall 1..1000 on revisions
//   D4  both-or-neither credential pair, composite tenant FKs, unique names and numbers
//   D11 connection tests: one open test per connection, status/field shape, generic result codes only.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Direct-SQL tests of Connections, ConnectionRevisions and ConnectionTests; see the file header.</summary>
public sealed class ConnectorConnectionSqlTests
{
    /// <summary>Creates a definition and a connection with a Draft revision 1 authored by the maker.</summary>
    /// <param name="f">The fixture.</param>
    /// <returns>Definition id, connection id and revision id.</returns>
    private static async Task<(Guid DefinitionId, Guid ConnectionId, Guid RevisionId)> ConnectionWithDraftAsync(ConnectorFixture f)
    {
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var c = await NewConnectionAsync(f.TenantId, d, f.Maker);
        var r = await NewRevisionAsync(f.TenantId, c, f.Maker);
        return (d, c, r);
    }

    /// <summary>Creates a connection whose revision 1 is Active (made by the maker, activated by the checker) and pointed to.</summary>
    /// <param name="f">The fixture.</param>
    /// <returns>Definition id, connection id and the Active revision id.</returns>
    private static async Task<(Guid DefinitionId, Guid ConnectionId, Guid RevisionId)> ConnectionWithActiveAsync(ConnectorFixture f)
    {
        var (d, c, r) = await ConnectionWithDraftAsync(f);
        await ActivateRevisionAsync(r, f.Checker);
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", r), ("@C", c));
        return (d, c, r);
    }

    /// <summary>Reads a revision's status.</summary>
    private static async Task<string> RevisionStatusAsync(Guid revisionId) =>
        (await ScalarTextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", revisionId)))!;

    /// <summary>Reads one string value.</summary>
    private static async Task<string?> ScalarTextAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return (string?)await command.ExecuteScalarAsync();
    }

    // ---------------------------------------------------------------------------------------------------- C18

    /// <summary>The author activating their own revision is refused by the trigger (C18 d); a second user succeeds (C18 c).</summary>
    [Fact]
    public async Task C18_AuthorCannotActivateOwnRevision_ButSecondUserCan()
    {
        var f = await NewFixtureAsync();
        var (_, _, r) = await ConnectionWithDraftAsync(f);

        var error = await FailsAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = AuthoredBy, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@R", r));
        Assert.Equal(50365, error.Number);
        Assert.Equal("Draft", await RevisionStatusAsync(r));

        await ActivateRevisionAsync(r, f.Checker);
        Assert.Equal("Active", await RevisionStatusAsync(r));
    }

    /// <summary>Every content column of an Active revision refuses a change (C18 e).</summary>
    [Theory]
    [InlineData("BaseUrl = N'https://evil.example.test/'")]
    [InlineData("ParametersJson = N'{\"region\":\"x\"}'")]
    [InlineData("CredentialTargetType = N'HttpApi', CredentialScopeName = N'scope'")]
    [InlineData("MaxRecordsPerCall = 5")]
    [InlineData("AuthoredBy = @Other")]
    [InlineData("ActivatedBy = @Other")]
    [InlineData("ActivatedAt = DATEADD(DAY, 1, ActivatedAt)")]
    [InlineData("RevisionNumber = 9")]
    public async Task C18_ActiveRevision_RefusesChangeToEachColumn(string setClause)
    {
        var f = await NewFixtureAsync();
        var (_, _, r) = await ConnectionWithActiveAsync(f);
        var error = await FailsAsync($"UPDATE connectors.ConnectionRevisions SET {setClause} WHERE RevisionId = @R;", ("@R", r), ("@Other", FixedUser(6)));
        Assert.Equal(50363, error.Number);
    }

    /// <summary>Superseded and Discarded revisions are frozen too.</summary>
    [Fact]
    public async Task C18_SupersededAndDiscardedRevisions_AreImmutable()
    {
        var f = await NewFixtureAsync();
        var (_, c, r1) = await ConnectionWithActiveAsync(f);
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", r1));
        Assert.Equal(50363, (await FailsAsync("UPDATE connectors.ConnectionRevisions SET BaseUrl = N'https://x.example.test' WHERE RevisionId = @R;", ("@R", r1))).Number);

        var r2 = await NewRevisionAsync(f.TenantId, c, f.Maker, number: 2);
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Discarded' WHERE RevisionId = @R;", ("@R", r2));
        Assert.Equal(50363, (await FailsAsync("UPDATE connectors.ConnectionRevisions SET BaseUrl = N'https://x.example.test' WHERE RevisionId = @R;", ("@R", r2))).Number);
    }

    /// <summary>Only Draft to Active, Draft to Discarded and Active to Superseded are legal status moves.</summary>
    [Fact]
    public async Task C18_StatusMoves_OnlyAllowedEdges()
    {
        var f = await NewFixtureAsync();
        var (_, c, active) = await ConnectionWithActiveAsync(f);
        var draft = await NewRevisionAsync(f.TenantId, c, f.Maker, number: 2);
        // each statement carries the activation columns the target status needs, so the CHECK passes and the trigger is what decides
        const string set = "UPDATE connectors.ConnectionRevisions SET Status = @S, ActivatedBy = CASE WHEN @S IN (N'Active', N'Superseded') THEN @U END, ActivatedAt = CASE WHEN @S IN (N'Active', N'Superseded') THEN SYSUTCDATETIME() END WHERE RevisionId = @R;";
        var u = ("@U", (object?)f.Checker);

        Assert.Equal(50364, (await FailsAsync(set, ("@S", "Discarded"), ("@R", active), u)).Number);
        Assert.Equal(50364, (await FailsAsync(set, ("@S", "Superseded"), ("@R", draft), u)).Number);

        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", active));
        Assert.Equal(50364, (await FailsAsync(set, ("@S", "Active"), ("@R", active), u)).Number);
        Assert.Equal(50364, (await FailsAsync(set, ("@S", "Discarded"), ("@R", active), u)).Number);

        await ExecAsync(set, ("@S", "Discarded"), ("@R", draft), u);
        Assert.Equal(50364, (await FailsAsync(set, ("@S", "Active"), ("@R", draft), u)).Number);
        Assert.Equal(50364, (await FailsAsync(set, ("@S", "Superseded"), ("@R", draft), u)).Number);

        // a move back to Draft is stopped earlier by the CHECK (a Draft carries no activation audit) or by the one-Draft index
        var toDraft = await FailsAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Draft' WHERE RevisionId = @R;", ("@R", active));
        Assert.Contains(toDraft.Number, new[] { 547, 2601 });
    }

    /// <summary>Activation cannot change the reviewed content in the same statement.</summary>
    [Fact]
    public async Task C18_ContentCannotChangeWhileActivating()
    {
        var f = await NewFixtureAsync();
        var (_, _, r) = await ConnectionWithDraftAsync(f);
        var error = await FailsAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME(), BaseUrl = N'https://swapped.example.test/' WHERE RevisionId = @R;",
            ("@U", f.Checker), ("@R", r));
        Assert.Equal(50366, error.Number);
        Assert.Equal("Draft", await RevisionStatusAsync(r));
    }

    /// <summary>A Draft revision can be edited freely until it is activated.</summary>
    [Fact]
    public async Task C18_DraftRevision_IsEditable()
    {
        var f = await NewFixtureAsync();
        var (_, _, r) = await ConnectionWithDraftAsync(f);
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET BaseUrl = N'https://other.example.test/', MaxRecordsPerCall = 7, AuthoredBy = @U WHERE RevisionId = @R;", ("@U", f.Checker), ("@R", r));
    }

    /// <summary>Activation as the service performs it: supersede the old, activate the new, move the pointer, one transaction (C18 c).</summary>
    [Fact]
    public async Task C18_Activation_SupersedesPreviousAndMovesPointerInOneTransaction()
    {
        var f = await NewFixtureAsync();
        var (_, c, r1) = await ConnectionWithActiveAsync(f);
        var r2 = await NewRevisionAsync(f.TenantId, c, f.Maker, number: 2);

        await ExecAsync(@"
BEGIN TRANSACTION;
UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @Old;
UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @New;
UPDATE connectors.Connections SET ActiveRevisionId = @New WHERE ConnectionId = @C;
COMMIT;",
            ("@Old", r1), ("@New", r2), ("@U", f.Checker), ("@C", c));

        Assert.Equal("Superseded", await RevisionStatusAsync(r1));
        Assert.Equal("Active", await RevisionStatusAsync(r2));
        Assert.Equal(r2.ToString(), await ScalarTextAsync("SELECT CONVERT(NVARCHAR(36), ActiveRevisionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", c)), ignoreCase: true);
    }

    /// <summary>Two Active revisions of one connection are impossible, and so are two Drafts.</summary>
    [Fact]
    public async Task C18_OneDraftAndOneActivePerConnection()
    {
        var f = await NewFixtureAsync();
        var (_, c, _) = await ConnectionWithActiveAsync(f);
        var r2 = await NewRevisionAsync(f.TenantId, c, f.Maker, number: 2);

        var secondDraft = await Assert.ThrowsAsync<SqlException>(() => NewRevisionAsync(f.TenantId, c, f.Maker, number: 3));
        Assert.Contains(secondDraft.Number, new[] { 2601, 2627 });

        var secondActive = await Assert.ThrowsAsync<SqlException>(() => ActivateRevisionAsync(r2, f.Checker));
        Assert.Contains(secondActive.Number, new[] { 2601, 2627 });
    }

    /// <summary>The Active pointer must name an Active revision of the same connection.</summary>
    [Fact]
    public async Task C18_ActivePointer_MustNameActiveRevisionOfThisConnection()
    {
        var f = await NewFixtureAsync();
        var (_, c, _) = await ConnectionWithActiveAsync(f);
        var draft = await NewRevisionAsync(f.TenantId, c, f.Maker, number: 2);
        Assert.Equal(50362, (await FailsAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", draft), ("@C", c))).Number);

        await using var secondTenant = await HoldSecondTenantAsync();
        var (_, _, foreign) = await ConnectionWithActiveAsync(await NewFixtureAsync(FixedTestData.TestSettings));
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", foreign), ("@C", c))).Number);
    }

    /// <summary>A revision is born a Draft, and only a Draft can be deleted.</summary>
    [Fact]
    public async Task C18_InsertAndDeleteRules()
    {
        var f = await NewFixtureAsync();
        var (_, c, active) = await ConnectionWithActiveAsync(f);
        // the Active revision is also held by Connections.ActiveRevisionId, so the FK (547) may answer first; a Superseded one reaches the trigger
        Assert.Contains((await FailsAsync("DELETE FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", active))).Number, new[] { 547, 50368 });
        var discarded = await NewRevisionAsync(f.TenantId, c, f.Maker, number: 9);
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Discarded' WHERE RevisionId = @R;", ("@R", discarded));
        Assert.Equal(50368, (await FailsAsync("DELETE FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", discarded))).Number);

        // a connection with no Active revision, so the one-Active index does not answer before the trigger
        var (_, bare, _) = await ConnectionWithDraftAsync(f);
        var born = await FailsAsync(
            "INSERT INTO connectors.ConnectionRevisions (ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, AuthoredBy, ActivatedBy, ActivatedAt) VALUES (@C, @T, 5, N'Active', N'https://a.example.test', @A, @B, SYSUTCDATETIME());",
            ("@C", bare), ("@T", f.TenantId), ("@A", f.Maker), ("@B", f.Checker));
        Assert.Equal(50367, born.Number);

        var draft = await NewRevisionAsync(f.TenantId, c, f.Maker, number: 2);
        await ExecAsync("DELETE FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", draft));
    }

    /// <summary>Connection identity (definition, creator) never changes; name, description and archive audit do.</summary>
    [Fact]
    public async Task D4_ConnectionIdentityImmutable_NameEditable()
    {
        var f = await NewFixtureAsync();
        var (d, c, _) = await ConnectionWithDraftAsync(f);
        var other = await NewDefinitionAsync(f.TenantId, f.Maker);
        Assert.Equal(50361, (await FailsAsync("UPDATE connectors.Connections SET DefinitionId = @D WHERE ConnectionId = @C;", ("@D", other), ("@C", c))).Number);
        Assert.Equal(50361, (await FailsAsync("UPDATE connectors.Connections SET CreatedBy = @U WHERE ConnectionId = @C;", ("@U", f.Checker), ("@C", c))).Number);

        await ExecAsync("UPDATE connectors.Connections SET Name = @N, Description = N'd', ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@N", FixedTestData.UniqueName("renamed")), ("@U", f.Checker), ("@C", c));
        Assert.Equal(d.ToString(), await ScalarTextAsync("SELECT CONVERT(NVARCHAR(36), DefinitionId) FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", c)), ignoreCase: true);
    }

    /// <summary>A connection name is unique per tenant; composite FKs keep a connection and a revision inside one tenant.</summary>
    [Fact]
    public async Task D4_UniqueNameAndCompositeTenantFks()
    {
        var a = await NewFixtureAsync();
        var b = await NewFixtureAsync(FixedTestData.AcmeCorp);
        var defA = await NewDefinitionAsync(a.TenantId, a.Maker);
        var c = await NewConnectionAsync(a.TenantId, defA, a.Maker);
        var name = await ScalarTextAsync("SELECT Name FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", c));

        var dup = await FailsAsync("INSERT INTO connectors.Connections (TenantId, DefinitionId, Name, CreatedBy) VALUES (@T, @D, @N, @U);", ("@T", a.TenantId), ("@D", defA), ("@N", name), ("@U", a.Maker));
        Assert.Equal(2627, dup.Number);

        var crossRevision = await Assert.ThrowsAsync<SqlException>(() => NewRevisionAsync(b.TenantId, c, b.Maker));
        Assert.Equal(547, crossRevision.Number);

        var r1 = await NewRevisionAsync(a.TenantId, c, a.Maker);
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Discarded' WHERE RevisionId = @R;", ("@R", r1));
        var dupNumber = await Assert.ThrowsAsync<SqlException>(() => NewRevisionAsync(a.TenantId, c, a.Maker, number: 1));
        Assert.Equal(2627, dupNumber.Number);
    }

    /// <summary>The credential target and scope are both set or both null.</summary>
    [Theory]
    [InlineData("N'HttpApi'", "NULL", false)]
    [InlineData("NULL", "N'scope'", false)]
    [InlineData("N'HttpApi'", "N'scope'", true)]
    [InlineData("NULL", "NULL", true)]
    public async Task D4_CredentialPair_BothOrNeither(string target, string scope, bool allowed)
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var c = await NewConnectionAsync(f.TenantId, d, f.Maker);
        var sql = $"INSERT INTO connectors.ConnectionRevisions (ConnectionId, TenantId, RevisionNumber, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@C, @T, 1, N'https://a.example.test', {target}, {scope}, @A);";
        var parameters = new (string, object?)[] { ("@C", c), ("@T", f.TenantId), ("@A", f.Maker) };
        if (allowed)
        {
            await ExecAsync(sql, parameters);
        }
        else
        {
            Assert.Equal(547, (await FailsAsync(sql, parameters)).Number);
        }
    }

    /// <summary>C34: the revision record cap is 1..1000, enforced by CHECK.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(1001, false)]
    [InlineData(1, true)]
    [InlineData(1000, true)]
    public async Task C34_RevisionMaxRecordsPerCall_Between1And1000(int cap, bool allowed)
    {
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var c = await NewConnectionAsync(f.TenantId, d, f.Maker);
        const string sql = "INSERT INTO connectors.ConnectionRevisions (ConnectionId, TenantId, RevisionNumber, BaseUrl, MaxRecordsPerCall, AuthoredBy) VALUES (@C, @T, 1, N'https://a.example.test', @M, @A);";
        var parameters = new (string, object?)[] { ("@C", c), ("@T", f.TenantId), ("@M", cap), ("@A", f.Maker) };
        if (allowed)
        {
            await ExecAsync(sql, parameters);
        }
        else
        {
            Assert.Equal(547, (await FailsAsync(sql, parameters)).Number);
        }
    }

    /// <summary>Other revision CHECKs: parameters must be JSON, a Draft carries no activation audit, a bogus status is refused.</summary>
    [Fact]
    public async Task D4_RevisionChecks()
    {
        var f = await NewFixtureAsync();
        var (_, c, r) = await ConnectionWithDraftAsync(f);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionRevisions SET ParametersJson = N'nope' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionRevisions SET ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", f.Checker), ("@R", r))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Bogus' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionRevisions SET BaseUrl = N'' WHERE RevisionId = @R;", ("@R", r))).Number);
        Assert.NotEqual(Guid.Empty, c);
    }

    // ---------------------------------------------------------------------------------------------------- D11

    /// <summary>Inserts a connection test row and returns its id.</summary>
    private static async Task<Guid> NewTestAsync(ConnectorFixture f, Guid connectionId, Guid revisionId)
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy) VALUES (@I, @T, @C, @R, @U);",
            ("@I", id), ("@T", f.TenantId), ("@C", connectionId), ("@R", revisionId), ("@U", f.Maker));
        return id;
    }

    /// <summary>Only one open (Pending or Running) test per connection; a completed or expired one frees the slot.</summary>
    [Fact]
    public async Task D11_OneOpenTestPerConnection()
    {
        var f = await NewFixtureAsync();
        var (_, c, r) = await ConnectionWithDraftAsync(f);
        var t1 = await NewTestAsync(f, c, r);

        var second = await Assert.ThrowsAsync<SqlException>(() => NewTestAsync(f, c, r));
        Assert.Contains(second.Number, new[] { 2601, 2627 });

        await ExecAsync("UPDATE connectors.ConnectionTests SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'runner-1' WHERE TestId = @T;", ("@T", t1));
        var stillOpen = await Assert.ThrowsAsync<SqlException>(() => NewTestAsync(f, c, r));
        Assert.Contains(stillOpen.Number, new[] { 2601, 2627 });

        await ExecAsync("UPDATE connectors.ConnectionTests SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK', HttpStatus = 200, ElapsedMs = 12 WHERE TestId = @T;", ("@T", t1));
        var t2 = await NewTestAsync(f, c, r);
        await ExecAsync("UPDATE connectors.ConnectionTests SET Status = N'Running', ClaimedAt = DATEADD(MINUTE, -3, SYSUTCDATETIME()), ClaimedBy = N'runner-1' WHERE TestId = @T;", ("@T", t2));
        await ExecAsync("UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME() WHERE TestId = @T;", ("@T", t2));
        await NewTestAsync(f, c, r);
    }

    /// <summary>The status/field shape, result codes and numeric ranges are enforced; only generic codes can be stored.</summary>
    [Fact]
    public async Task D11_StatusFieldShapeAndResultCodeChecks()
    {
        var f = await NewFixtureAsync();
        var (_, c, r) = await ConnectionWithDraftAsync(f);
        var t = await NewTestAsync(f, c, r);

        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionTests SET Status = N'Completed', ClaimedAt = SYSUTCDATETIME(), CompletedAt = SYSUTCDATETIME() WHERE TestId = @T;", ("@T", t))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionTests SET Status = N'Running' WHERE TestId = @T;", ("@T", t))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionTests SET Status = N'Completed', ClaimedAt = SYSUTCDATETIME(), CompletedAt = SYSUTCDATETIME(), ResultCode = N'connect to 10.0.0.1 refused' WHERE TestId = @T;", ("@T", t))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionTests SET Status = N'Completed', ClaimedAt = SYSUTCDATETIME(), CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK', HttpStatus = 99 WHERE TestId = @T;", ("@T", t))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionTests SET Status = N'Completed', ClaimedAt = SYSUTCDATETIME(), CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK', ElapsedMs = -1 WHERE TestId = @T;", ("@T", t))).Number);
        Assert.Equal(547, (await FailsAsync("UPDATE connectors.ConnectionTests SET Status = N'Bogus' WHERE TestId = @T;", ("@T", t))).Number);
    }

    /// <summary>A test row's revision must belong to its connection, and its tenant to the connection's tenant (composite FKs).</summary>
    [Fact]
    public async Task D11_CompositeForeignKeys()
    {
        var f = await NewFixtureAsync();
        var (_, c, _) = await ConnectionWithDraftAsync(f);
        var (_, _, otherRevision) = await ConnectionWithDraftAsync(f);
        var wrongRevision = await Assert.ThrowsAsync<SqlException>(() => NewTestAsync(f, c, otherRevision));
        Assert.Equal(547, wrongRevision.Number);

        await using var secondTenant = await HoldSecondTenantAsync();
        var other = await NewFixtureAsync(FixedTestData.TestSettings);
        var (_, c2, r2) = await ConnectionWithDraftAsync(other);
        var wrongTenant = await Assert.ThrowsAsync<SqlException>(() => NewTestAsync(f, c2, r2));
        Assert.Equal(547, wrongTenant.Number);
    }
}
