// File: ConnectionServiceTests.cs
// Real-database tests of the connection service (build-connector-framework part 1; controls C1, C2, C5, C17 to C23, C27 to C29). The real
// SQL stores and services run over the test database. The SQL triggers (author != activator, immutability of an Active revision) have their
// own tests (ConnectorConnectionSqlTests); these prove the SERVICE rules and the data effects of an activation, a discard, an archive and a
// test request. Claims about stored data are checked with plain SQL that bypasses the services.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Connections: revisions, maker-checker activation, validation, kill switch, tests, isolation.</summary>
public sealed class ConnectionServiceTests : SettingsTenantTests
{
    /// <summary>The per-tenant duplicate-name test needs a second tenant that keeps durable rows, so this class holds Test Isolation too.</summary>
    protected override bool WithOther => true;

    /// <summary>C18 (a): a connection PUT changes the name and description only; the service has no way to change a security field except through a revision.</summary>
    [Fact]
    public async Task Rename_ChangesNothingSecurityRelevant()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var (connectionId, revisionId) = await ActiveConnectionAsync(maker, checker, definitionId, "invoke");
        var before = await checker.Connections.GetRevisionAsync(revisionId, default);

        var renamed = FixedTestData.UniqueName("renamed");
        await maker.Connections.UpdateDetailsAsync(connectionId, renamed, "new text", default);

        var detail = await checker.Connections.GetAsync(connectionId, default);
        Assert.Equal((renamed, "new text"), (detail.Connection.Name, detail.Connection.Description));
        var after = await checker.Connections.GetRevisionAsync(revisionId, default);
        Assert.Equal((before.BaseUrl, before.ParametersJson, before.CredentialScopeName, before.MaxRecordsPerCall), (after.BaseUrl, after.ParametersJson, after.CredentialScopeName, after.MaxRecordsPerCall));
        Assert.Equal(revisionId, detail.Connection.ActiveRevisionId);
    }

    /// <summary>C18 (b), (c): the author of a revision cannot activate it; a second person with connectors.publish does; the previous Active revision becomes Superseded and ActiveRevisionId moves.</summary>
    [Fact]
    public async Task ActivationNeedsASecondPerson_AndSupersedesThePreviousRevision()
    {
        var tenant = await HeldTenantAsync();
        var author = ActAsConnector(tenant, UserFor(tenant, 6), ConnectorAdminCodes);
        var second = ActAsConnector(tenant, UserFor(tenant, 7), ConnectorAdminCodes);
        var (definitionId, _) = await PublishedDefinitionAsync(author, second);

        var created = await author.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("main"), "d", Revision(), default);
        var first = await author.Connections.GetRevisionAsync(created.RevisionId, default);
        await Assert.ThrowsAsync<ConnectorMakerCheckerException>(() => author.Connections.ActivateRevisionAsync(created.RevisionId, first.RowVersion, default));
        Assert.Null((await author.Connections.GetAsync(created.ConnectionId, default)).Connection.ActiveRevisionId);

        await second.Connections.ActivateRevisionAsync(created.RevisionId, first.RowVersion, default);
        var detail = await author.Connections.GetAsync(created.ConnectionId, default);
        Assert.Equal(created.RevisionId, detail.Connection.ActiveRevisionId);
        Assert.Equal(second.UserId, detail.Revisions.Single().ActivatedBy);

        // a new draft (by the author) is activated by the second person: the old one is Superseded in the same step
        var draftId = await author.Connections.SaveDraftRevisionAsync(created.ConnectionId, Revision(baseUrl: "https://" + AllowedHost + "/v2", cap: 50), default);
        Assert.NotEqual(created.RevisionId, draftId);
        var draft = await second.Connections.GetRevisionAsync(draftId, default);
        await second.Connections.ActivateRevisionAsync(draftId, draft.RowVersion, default);
        var after = await author.Connections.GetAsync(created.ConnectionId, default);
        Assert.Equal(draftId, after.Connection.ActiveRevisionId);
        Assert.Equal(new[] { "Active", "Superseded" }, after.Revisions.OrderByDescending(r => r.RevisionNumber).Select(r => r.Status).ToArray());
        Assert.Equal(50, after.Revisions.First(r => r.RevisionId == draftId).MaxRecordsPerCall);
    }

    /// <summary>C5: a stale token is a conflict and the revision stays a draft; a missing token is 428; two concurrent activations with one token: exactly one wins.</summary>
    [Fact]
    public async Task ActivationConcurrency()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("c"), "", Revision(), default);
        var stale = (await checker.Connections.GetRevisionAsync(created.RevisionId, default)).RowVersion;
        await maker.Connections.SaveDraftRevisionAsync(created.ConnectionId, Revision(baseUrl: "https://" + AllowedHost + "/other"), default);

        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Connections.ActivateRevisionAsync(created.RevisionId, stale, default));
        Assert.Equal("Draft", await RevisionStatusAsync(created.RevisionId));
        await Assert.ThrowsAsync<AgentCatalogPreconditionRequiredException>(() => checker.Connections.ActivateRevisionAsync(created.RevisionId, null, default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => checker.Connections.ActivateRevisionAsync(created.RevisionId, "zz", default));

        var token = (await checker.Connections.GetRevisionAsync(created.RevisionId, default)).RowVersion;
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            try
            {
                await checker.Connections.ActivateRevisionAsync(created.RevisionId, token, default);
                return true;
            }
            catch (AgentCatalogConflictException)
            {
                return false;
            }
        })));
        Assert.Equal(1, outcomes.Count(won => won));
        Assert.Equal("Active", await RevisionStatusAsync(created.RevisionId));
    }

    /// <summary>C22: parameter values are validated against the definition's schema; a secret value is refused with a masked path and never echoed.</summary>
    [Fact]
    public async Task ParametersValidatedAgainstSchema()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        async Task<AgentCatalogValidationException> Refused(string parameters) => await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("p"), "", Revision() with { ParametersJson = parameters }, default));

        Assert.Contains((await Refused("{\"region\":\"asia\"}")).Details!, d => d.Code == "PARAMETER_ENUM");
        Assert.Contains((await Refused("{\"other\":1}")).Details!, d => d.Code == "PARAMETER_UNKNOWN");
        var secret = await Refused("{\"password\":\"hunter2-secret\"}");
        Assert.Contains(secret.Details!, d => d.Code == "LITERAL_SECRET");
        Assert.DoesNotContain("hunter2", secret.Message, StringComparison.Ordinal);
        await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("ok"), "", Revision() with { ParametersJson = "{\"region\":\"us\"}" }, default);
    }

    /// <summary>C23: an unknown scope, a wrong target type and a half-set pair are refused; the platform-listed scope passes; the base URL rule runs at save (C21).</summary>
    [Fact]
    public async Task RefusesUnknownScopeAndTargetType()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        async Task<AgentCatalogValidationException> Refused(ConnectionRevisionContent content) => await Assert.ThrowsAsync<AgentCatalogValidationException>(() =>
            maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("s"), "", content, default));

        Assert.Contains((await Refused(Revision("not-allowed-scope"))).Details!, d => d.Code == "CREDENTIAL_SCOPE_NOT_ALLOWED");
        Assert.Contains((await Refused(Revision("invoke") with { CredentialTargetType = "Database" })).Details!, d => d.Code == "CREDENTIAL_TARGET_INVALID");
        Assert.Contains((await Refused(Revision() with { CredentialScopeName = "invoke" })).Details!, d => d.Code == "CREDENTIAL_PAIR");
        Assert.Contains((await Refused(Revision("Bad Scope!"))).Details!, d => d.Code == "CREDENTIAL_SCOPE_INVALID");
        Assert.Contains((await Refused(Revision(baseUrl: "https://169.254.169.254/"))).Details!, d => d.Code == "BASE_URL_PRIVATE_ADDRESS"); // a fixed protection, not a list
        Assert.Contains((await Refused(Revision(baseUrl: "https://" + AllowedHost + "/?a=1"))).Details!, d => d.Code == "BASE_URL_QUERY");
        Assert.Contains((await Refused(Revision(cap: 1001))).Details!, d => d.Code == "MAX_RECORDS_INVALID");
        await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("good"), "", Revision("invoke", cap: 1000), default);
    }

    /// <summary>C34: a record cap of 1,000 is stored and 1,001 is refused before SQL (and by the CHECK constraint if it got there).</summary>
    [Fact]
    public async Task RecordCap_IsOneToOneThousand()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var ok = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("cap"), "", Revision(cap: 1), default);
        Assert.Equal(1, (await maker.Connections.GetRevisionAsync(ok.RevisionId, default)).MaxRecordsPerCall);
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => maker.Connections.SaveDraftRevisionAsync(ok.ConnectionId, Revision(cap: 0), default));
        var sql = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => ExecAsync("UPDATE connectors.ConnectionRevisions SET MaxRecordsPerCall = 1001 WHERE RevisionId = @R;", ("@R", ok.RevisionId)));
        Assert.Equal(547, sql.Number);
    }

    /// <summary>Discard moves the draft to Discarded (404 when there is none); a discarded revision can no longer be activated.</summary>
    [Fact]
    public async Task DiscardDraft()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("d"), "", Revision(), default);
        var token = (await checker.Connections.GetRevisionAsync(created.RevisionId, default)).RowVersion;

        await maker.Connections.DiscardDraftAsync(created.ConnectionId, default);

        Assert.Equal("Discarded", await RevisionStatusAsync(created.RevisionId));
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => maker.Connections.DiscardDraftAsync(created.ConnectionId, default));
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => checker.Connections.ActivateRevisionAsync(created.RevisionId, token, default));
    }

    /// <summary>C17, C20: archive is single-person and idempotent; it records who and when, hides the connection from the default list and refuses new revisions and tests.</summary>
    [Fact]
    public async Task ArchiveIsAnAuditedKillSwitch()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var (connectionId, revisionId) = await ActiveConnectionAsync(maker, checker, definitionId);

        await maker.Connections.ArchiveAsync(connectionId, default);
        await maker.Connections.ArchiveAsync(connectionId, default);

        Assert.Equal(maker.UserId.ToString(), (await ScalarTextAsync("SELECT CAST(ArchivedBy AS NVARCHAR(50)) FROM connectors.Connections WHERE ConnectionId = @C;", connectionId)).ToLowerInvariant());
        Assert.DoesNotContain(await checker.Connections.ListAsync(null, false, default), c => c.ConnectionId == connectionId);
        Assert.Contains(await checker.Connections.ListAsync(null, true, default), c => c.ConnectionId == connectionId && c.IsArchived);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Connections.SaveDraftRevisionAsync(connectionId, Revision(), default));
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Connections.RequestTestAsync(connectionId, revisionId, default));
        Assert.Equal(checker.UserId.ToString(), (await ScalarTextAsync("SELECT CAST(ActivatedBy AS NVARCHAR(50)) FROM connectors.ConnectionRevisions WHERE RevisionId = @C;", revisionId)).ToLowerInvariant());
    }

    /// <summary>C2: tenant B gets the same not-found as for a random id on every connection operation, lists never mix, and nothing of A changes.</summary>
    [Fact]
    public async Task TenantIsolation_SameNotFound()
    {
        var (_, makerA, checkerA) = await NewTenantAsync(HeldTenant);
        var (_, makerB, checkerB) = await NewTenantAsync(FixedTestData.AcmeCorp);
        var (definitionA, _) = await PublishedDefinitionAsync(makerA, checkerA);
        var (connectionA, revisionA) = await ActiveConnectionAsync(makerA, checkerA, definitionA);
        var draftA = await makerA.Connections.SaveDraftRevisionAsync(connectionA, Revision(baseUrl: "https://" + AllowedHost + "/x"), default);
        var token = (await checkerA.Connections.GetRevisionAsync(draftA, default)).RowVersion;
        var testA = await makerA.Connections.RequestTestAsync(connectionA, null, default);

        async Task<string> Probe(Guid definitionId, Guid connectionId, Guid revisionId, Guid testId)
        {
            var messages = new List<string>();
            async Task Record(Func<Task> call) => messages.Add((await Assert.ThrowsAsync<AgentCatalogNotFoundException>(call)).Message);
            await Record(() => checkerB.Connections.GetAsync(connectionId, default));
            await Record(() => checkerB.Connections.GetRevisionAsync(revisionId, default));
            await Record(() => makerB.Connections.UpdateDetailsAsync(connectionId, "x", null, default));
            await Record(() => makerB.Connections.SaveDraftRevisionAsync(connectionId, Revision(), default));
            await Record(() => checkerB.Connections.ActivateRevisionAsync(revisionId, token, default));
            await Record(() => makerB.Connections.DiscardDraftAsync(connectionId, default));
            await Record(() => makerB.Connections.ArchiveAsync(connectionId, default));
            await Record(() => makerB.Connections.RequestTestAsync(connectionId, null, default));
            await Record(() => checkerB.Connections.GetTestAsync(connectionId, testId, default));
            await Record(() => makerB.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("x"), "", Revision(), default));
            return string.Join("|", messages);
        }

        var foreign = await Probe(definitionA, connectionA, draftA, testA.TestId);
        var random = await Probe(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(random, foreign);
        Assert.DoesNotContain(await checkerB.Connections.ListAsync(null, true, default), c => c.ConnectionId == connectionA);
        Assert.Equal("Draft", await RevisionStatusAsync(draftA));
        Assert.Equal("Active", await RevisionStatusAsync(revisionA));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C;", ("@C", connectionA)));
    }

    /// <summary>C27, C28: a test request inserts one Pending row of ids for the caller and the revision, no result; nothing contacts the data source (this service has no HTTP dependency); the read returns the generic fields.</summary>
    [Fact]
    public async Task TestRequest_InsertsAPendingRowOfIdsOnly()
    {
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("t"), "", Revision(), default);

        // a checker can test the DRAFT before activating it
        var test = await checker.Connections.RequestTestAsync(created.ConnectionId, created.RevisionId, default);

        Assert.Equal("Pending", test.Status);
        Assert.Null(test.ResultCode);
        Assert.Equal(created.RevisionId, test.RevisionId);
        var read = await checker.Connections.GetTestAsync(created.ConnectionId, test.TestId, default);
        Assert.Equal(test.TestId, read.TestId);
        Assert.Equal(checker.UserId.ToString(), (await ScalarTextAsync("SELECT CAST(RequestedBy AS NVARCHAR(50)) FROM connectors.ConnectionTests WHERE TestId = @C;", test.TestId)).ToLowerInvariant());
        Assert.Equal(tenant.ToString(), (await ScalarTextAsync("SELECT CAST(TenantId AS NVARCHAR(50)) FROM connectors.ConnectionTests WHERE TestId = @C;", test.TestId)).ToLowerInvariant());
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TestId = @C AND Status = N'Pending' AND ClaimedAt IS NULL AND ResultCode IS NULL AND HttpStatus IS NULL AND ElapsedMs IS NULL;", ("@C", test.TestId)));

        var constructors = typeof(AgentPlatform.AgentCatalog.Application.Connectors.ConnectionService).GetConstructors().Single().GetParameters();
        Assert.DoesNotContain(constructors, p => p.ParameterType.Namespace?.StartsWith("System.Net", StringComparison.Ordinal) == true);
    }

    /// <summary>C29: a second request while one is open is a conflict (409); the 11th request of a tenant within a minute is rate-limited (429); a request needs connectors.manage.</summary>
    [Fact]
    public async Task TestLimits()
    {
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("l"), "", Revision(), default);
        await maker.Connections.RequestTestAsync(created.ConnectionId, null, default);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => maker.Connections.RequestTestAsync(created.ConnectionId, null, default));

        // nine more connections tested once each: ten in the minute so far; the eleventh request (any connection) is refused
        for (var i = 0; i < 9; i++)
        {
            var other = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName($"l{i}"), "", Revision(), default);
            await maker.Connections.RequestTestAsync(other.ConnectionId, null, default);
        }

        var last = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("last"), "", Revision(), default);
        await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => maker.Connections.RequestTestAsync(last.ConnectionId, null, default));

        var viewer = ActAsConnector(tenant, UserFor(tenant, 6), ViewerCodes);
        await Assert.ThrowsAsync<AgentCatalogAuthorizationException>(() => viewer.Connections.RequestTestAsync(last.ConnectionId, null, default));
    }

    /// <summary>C29: two requests racing for one connection insert exactly one open row.</summary>
    [Fact]
    public async Task ConcurrentTestRequests_InsertOneOpenRow()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("r"), "", Revision(), default);
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            try
            {
                await maker.Connections.RequestTestAsync(created.ConnectionId, null, default);
                return true;
            }
            catch (AgentCatalogConflictException)
            {
                return false;
            }
        })));
        Assert.Equal(1, outcomes.Count(x => x));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C AND Status IN (N'Pending', N'Running');", ("@C", created.ConnectionId)));
    }

    /// <summary>A duplicate connection name in the tenant is a conflict; the same name in another tenant is fine; a definition of another tenant is not found.</summary>
    [Fact]
    public async Task DuplicateName_IsAConflict_PerTenant()
    {
        var (_, makerA, checkerA) = await NewTenantAsync(HeldTenant);
        var (_, makerB, checkerB) = await NewTenantAsync(HeldOtherTenant);
        var (definitionA, _) = await PublishedDefinitionAsync(makerA, checkerA);
        var (definitionB, _) = await PublishedDefinitionAsync(makerB, checkerB);
        var shared = FixedTestData.UniqueName("shared-name");
        await makerA.Connections.CreateAsync(definitionA, shared, "", Revision(), default);
        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => makerA.Connections.CreateAsync(definitionA, shared, "", Revision(), default));
        await makerB.Connections.CreateAsync(definitionB, shared, "", Revision(), default);
        await Assert.ThrowsAsync<AgentCatalogNotFoundException>(() => makerB.Connections.CreateAsync(definitionA, FixedTestData.UniqueName("other-name"), "", Revision(), default));
    }

    private static async Task<string> RevisionStatusAsync(Guid revisionId) =>
        await ScalarTextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @C;", revisionId);

    private static async Task<string> ScalarTextAsync(string sql, Guid id)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@C", id);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture)!;
    }
}
