// File: AssetCredentialLinkLockTests.cs
// build-project-connections D5, D7 and SE-P10 over the REAL EfAssetStore and AssetWriterService on the real test database (migration 0069 applied; never a fake):
//   * the Credential kind: a new asset has none; the kind is set and cleared through the writer; an unknown kind is refused (400, AssetInvalidInputException) before the store; an upsert
//     that states no kind keeps the stored one; a kind is never stored on a non-Credential asset;
//   * CREDENTIAL_ASSET_LINKED: while a LIVE project link has a Pending or Approved revision on the asset, changing its pair, changing its kind, replacing it by another asset type under the
//     same name and deleting it are all refused with CredentialAssetLinkedException naming the connection (and change nothing); rewriting the same pair and kind is fine;
//   * once the link is removed (or its revision is no longer Pending or Approved) the same writes work, except that a delete is still refused while a historical revision refers to the
//     asset through the foreign key (the exception then names no connection);
//   * the check runs inside the write's transaction: two concurrent attempts to change a linked asset all fail, none slips through;
//   * (revision cycle 1, QA-P01) REAL BARRIER RACES between the real link store (request, approve) and the asset writer changing the asset's pair: each iteration releases both threads at once, exactly one
//     side loses (CREDENTIAL_ASSET_LINKED for the asset write, or a coded link refusal for the request), and after every iteration no Pending or Approved link revision names a pair that differs from its asset's.

namespace AgentPlatform.AssetsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

/// <summary>The Credential kind and the project-link lock on Credential assets, against the real store.</summary>
public sealed class AssetCredentialLinkLockTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync()
    {
        _hold = await TestTenantHold.AcquireAsync(withOther: false);
        _maker = null;
        _checker = null;
    }

    /// <summary>The maker and checker fixed users of the current test, handed out once so a looping test does not use up the tenant's few users.</summary>
    private static Guid? _maker;

    private static Guid? _checker;

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    private sealed record World(Guid TenantId, Guid UserId, Guid CheckerId, Guid ProjectId, string ConnectionName, Guid ConnectionId);

    /// <summary>Builds the real writer over a real EfAssetStore for one tenant; permission and project checks are fakes that allow.</summary>
    private static AssetWriterService BuildWriter(Guid tenantId) =>
        new(
            new EfAssetStore(TestSupport.BuildTenantScopedContext(tenantId)),
            new FakePermissionChecker { GrantAll = true },
            new FakeProjectValidator { Exists = true },
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(Guid.NewGuid()),
            TimeProvider.System,
            NullLogger<AssetWriterService>.Instance);

    private static async Task<World> SeedAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT links {Guid.NewGuid():N}");
        var userId = _maker ??= await TestSupport.SeedUserAsync(connection, tenantId, "Maker");
        var checkerId = _checker ??= await TestSupport.SeedUserAsync(connection, tenantId, "Checker");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Project {Guid.NewGuid():N}");
        var definition = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var name = "Erp " + connectionId.ToString("N")[..8];
        await ExecAsync(
            connection,
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'HttpApi', N'generic', N'Test definition', N'globe', @U);
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@D", definition), ("@T", tenantId), ("@K", "d" + definition.ToString("N")[..12]), ("@U", userId), ("@C", connectionId), ("@N", name));
        return new World(tenantId, userId, checkerId, projectId, name, connectionId);
    }

    private static async Task ExecAsync(SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await ExecAsync(connection, sql, parameters);
    }

    private static async Task<T?> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    private static Task<Guid> AssetIdAsync(World w, string name, Guid? project) =>
        ScalarAsync<Guid>("SELECT AssetId FROM assets.Assets WHERE TenantId = @T AND Name = @N AND ((ProjectId IS NULL AND @P IS NULL) OR ProjectId = @P);", ("@T", w.TenantId), ("@N", name), ("@P", project));

    private static Task<string?> KindAsync(Guid assetId) => ScalarAsync<string>("SELECT CredentialKind FROM assets.Assets WHERE AssetId = @A;", ("@A", assetId));

    /// <summary>Links the asset to the world's connection through the legal path: Pending request by the maker, then (when <paramref name="approve"/>) approval by the checker.</summary>
    private static async Task<(Guid LinkId, Guid RevisionId)> LinkAsync(World w, Guid assetId, string target, string scope, bool approve)
    {
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", link), ("@T", w.TenantId), ("@C", w.ConnectionId), ("@P", w.ProjectId), ("@U", w.UserId));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, @Ty, @S, N'All', @U);",
            ("@R", revision), ("@L", link), ("@T", w.TenantId), ("@A", assetId), ("@Ty", target), ("@S", scope), ("@U", w.UserId));
        if (approve)
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", w.CheckerId), ("@R", revision));
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", revision), ("@L", link));
        }

        return (link, revision);
    }

    /// <summary>D5: a new Credential asset has no kind; the writer sets it, keeps it when a later upsert states none, and clears it with an empty or NotStated value; an unknown kind is refused before the store.</summary>
    [Fact]
    public async Task Kind_IsSet_Kept_Cleared_AndValidated()
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);

        await writer.CreateCredentialPointerAsync("plain", null, "Relational", "plain-scope");
        var id = await AssetIdAsync(w, "plain", null);
        Assert.Null(await KindAsync(id));

        await writer.UpsertCredentialPointerAsync("plain", null, "Relational", "plain-scope", "UsernamePassword");
        Assert.Equal("UsernamePassword", await KindAsync(id));

        await writer.UpsertCredentialPointerAsync("plain", null, "Relational", "plain-scope"); // the original overload states no kind: it keeps the stored one
        Assert.Equal("UsernamePassword", await KindAsync(id));

        await writer.UpsertCredentialPointerAsync("plain", null, "Relational", "plain-scope", "ApiCredential");
        Assert.Equal("ApiCredential", await KindAsync(id));

        await writer.UpsertCredentialPointerAsync("plain", null, "Relational", "plain-scope", "NotStated");
        Assert.Null(await KindAsync(id));

        await writer.UpsertCredentialPointerAsync("plain", null, "Relational", "plain-scope", "Microsoft365App");
        await writer.UpsertCredentialPointerAsync("plain", null, "Relational", "plain-scope", "");
        Assert.Null(await KindAsync(id));

        await Assert.ThrowsAsync<AssetInvalidInputException>(() => writer.UpsertCredentialPointerAsync("plain", null, "Relational", "plain-scope", "Password"));
        await Assert.ThrowsAsync<AssetInvalidInputException>(() => writer.CreateCredentialPointerAsync("other", null, "Relational", "other-scope", "usernamepassword")); // exact text only
        Assert.Null(await AssetIdOrNullAsync(w, "other"));
    }

    private static Task<Guid?> AssetIdOrNullAsync(World w, string name) =>
        ScalarAsync<Guid?>("SELECT AssetId FROM assets.Assets WHERE TenantId = @T AND Name = @N;", ("@T", w.TenantId), ("@N", name));

    /// <summary>D5: an asset that stops being a Credential drops its kind (the CHECK constraint says only Credential assets carry one).</summary>
    [Fact]
    public async Task Kind_IsDropped_WhenTheAssetBecomesAnotherType()
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);
        await writer.CreateCredentialPointerAsync("shape", null, "Browser", "shape-scope", "UsernamePassword");

        await writer.UpsertTextAsync("shape", null, "now text");

        var id = await AssetIdAsync(w, "shape", null);
        Assert.Null(await KindAsync(id));
        Assert.Equal("now text", await ScalarAsync<string>("SELECT TextValue FROM assets.Assets WHERE AssetId = @A;", ("@A", id)));
    }

    /// <summary>D7 / SE-P10: while a live link has a PENDING or APPROVED revision on the asset, every write that changes pair, kind or type, and a delete, is refused naming the connection; nothing changes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedAsset_RefusesPairKindTypeChangesAndDelete(bool approved)
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);
        await writer.CreateCredentialPointerAsync("Erp login", w.ProjectId, "Relational", "erp-scope", "UsernamePassword");
        var id = await AssetIdAsync(w, "Erp login", w.ProjectId);
        await LinkAsync(w, id, "Relational", "erp-scope", approved);

        var pair = await Assert.ThrowsAsync<CredentialAssetLinkedException>(() => writer.UpsertCredentialPointerAsync("Erp login", w.ProjectId, "Relational", "another-scope", "UsernamePassword"));
        Assert.Equal(new[] { w.ConnectionName }, pair.ConnectionNames);
        Assert.Contains(w.ConnectionName, pair.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<CredentialAssetLinkedException>(() => writer.UpsertCredentialPointerAsync("Erp login", w.ProjectId, "Browser", "erp-scope", "UsernamePassword")); // the target type is part of the pair
        await Assert.ThrowsAsync<CredentialAssetLinkedException>(() => writer.UpsertCredentialPointerAsync("Erp login", w.ProjectId, "Relational", "erp-scope", "ApiCredential"));
        await Assert.ThrowsAsync<CredentialAssetLinkedException>(() => writer.UpsertCredentialPointerAsync("Erp login", w.ProjectId, "Relational", "erp-scope", "NotStated"));
        await Assert.ThrowsAsync<CredentialAssetLinkedException>(() => writer.UpsertTextAsync("Erp login", w.ProjectId, "replaced by text")); // an upsert under the same name that changes the type
        await Assert.ThrowsAsync<CredentialAssetLinkedException>(() => writer.DeleteAsync("Erp login", w.ProjectId));

        Assert.Equal("UsernamePassword", await KindAsync(id));
        Assert.Equal("erp-scope", await ScalarAsync<string>("SELECT CredentialScopeName FROM assets.Assets WHERE AssetId = @A;", ("@A", id)));
        Assert.Equal(5, await ScalarAsync<byte>("SELECT AssetTypeId FROM assets.Assets WHERE AssetId = @A;", ("@A", id)));
    }

    /// <summary>D7: rewriting the SAME pair and kind (and not stating a kind) is not a change and works while linked.</summary>
    [Fact]
    public async Task LinkedAsset_AllowsAnUnchangedRewrite()
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);
        await writer.CreateCredentialPointerAsync("Erp login", w.ProjectId, "Relational", "erp-scope", "UsernamePassword");
        var id = await AssetIdAsync(w, "Erp login", w.ProjectId);
        await LinkAsync(w, id, "Relational", "erp-scope", approve: true);

        await writer.UpsertCredentialPointerAsync("Erp login", w.ProjectId, "Relational", "erp-scope", "UsernamePassword");
        await writer.UpsertCredentialPointerAsync("Erp login", w.ProjectId, "Relational", "erp-scope");

        Assert.Equal("UsernamePassword", await KindAsync(id));
    }

    /// <summary>D7: another asset (not named by the link) is free to change; and once the link is REMOVED the linked asset can change pair and kind again.</summary>
    [Fact]
    public async Task UnlinkedAssets_AndRemovedLinks_AreFree()
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);
        await writer.CreateCredentialPointerAsync("Linked", w.ProjectId, "Relational", "linked-scope", "UsernamePassword");
        await writer.CreateCredentialPointerAsync("Free", w.ProjectId, "Relational", "free-scope", "UsernamePassword");
        var linked = await AssetIdAsync(w, "Linked", w.ProjectId);
        var (linkId, _) = await LinkAsync(w, linked, "Relational", "linked-scope", approve: true);

        await writer.UpsertCredentialPointerAsync("Free", w.ProjectId, "Relational", "free-scope-2", "ApiCredential");
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L;", ("@U", w.UserId), ("@L", linkId));
        await writer.UpsertCredentialPointerAsync("Linked", w.ProjectId, "Relational", "linked-scope-2", "ApiCredential");

        Assert.Equal("ApiCredential", await KindAsync(linked));
        Assert.Equal("linked-scope-2", await ScalarAsync<string>("SELECT CredentialScopeName FROM assets.Assets WHERE AssetId = @A;", ("@A", linked)));
    }

    /// <summary>D7: a revision that is no longer Pending or Approved (Withdrawn) no longer locks the asset for pair and kind changes, but the foreign key still refuses a delete (no connection named).</summary>
    [Fact]
    public async Task WithdrawnRevision_NoLongerLocks_ButTheForeignKeyStillStopsADelete()
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);
        await writer.CreateCredentialPointerAsync("History", w.ProjectId, "Relational", "history-scope", "UsernamePassword");
        var id = await AssetIdAsync(w, "History", w.ProjectId);
        var (_, revision) = await LinkAsync(w, id, "Relational", "history-scope", approve: false);
        await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Withdrawn', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", w.UserId), ("@R", revision));

        await writer.UpsertCredentialPointerAsync("History", w.ProjectId, "Relational", "history-scope", "ApiCredential"); // free again

        var refused = await Assert.ThrowsAsync<CredentialAssetLinkedException>(() => writer.DeleteAsync("History", w.ProjectId));
        Assert.Empty(refused.ConnectionNames);
        Assert.NotNull(await AssetIdOrNullAsync(w, "History"));
    }

    /// <summary>An asset nobody links is deleted as before (idempotent for a missing one).</summary>
    [Fact]
    public async Task DeleteOfAnUnlinkedCredentialAsset_StillWorks()
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);
        await writer.CreateCredentialPointerAsync("Gone", null, "Browser", "gone-scope");

        await writer.DeleteAsync("Gone", null);
        await writer.DeleteAsync("Gone", null);

        Assert.Null(await AssetIdOrNullAsync(w, "Gone"));
    }

    /// <summary>SE-P10: the check holds under concurrency: many parallel attempts to change a linked asset's pair all fail, and the pair is unchanged.</summary>
    [Fact]
    public async Task ParallelChanges_OfALinkedAsset_AllFail()
    {
        var w = await SeedAsync();
        await BuildWriter(w.TenantId).CreateCredentialPointerAsync("Busy", w.ProjectId, "Relational", "busy-scope", "UsernamePassword");
        var id = await AssetIdAsync(w, "Busy", w.ProjectId);
        await LinkAsync(w, id, "Relational", "busy-scope", approve: true);

        var attempts = Enumerable.Range(0, 6).Select(async i =>
        {
            try
            {
                await BuildWriter(w.TenantId).UpsertCredentialPointerAsync("Busy", w.ProjectId, "Relational", "changed-" + i, "UsernamePassword");
                return "changed";
            }
            catch (CredentialAssetLinkedException)
            {
                return "refused";
            }
        }).ToArray();

        Assert.All(await Task.WhenAll(attempts), r => Assert.Equal("refused", r));
        Assert.Equal("busy-scope", await ScalarAsync<string>("SELECT CredentialScopeName FROM assets.Assets WHERE AssetId = @A;", ("@A", id)));
    }

    private const int RaceIterations = 12;

    private static SqlProjectConnectionLinkStore LinkStore() => new(TestSupport.ConnectionString);

    private static async Task<(World W, Guid AssetId, LinkAssetFacts Facts)> RaceWorldAsync(string name)
    {
        // One fixed tenant serves every iteration: clear the previous iteration's links and assets first (the lock is held).
        await LockedTenantPurge.PurgeAsync(FixedTestData.TestSettings);
        var w = await SeedAsync();
        await BuildWriter(w.TenantId).CreateCredentialPointerAsync(name, w.ProjectId, "Relational", "race-scope", "UsernamePassword");
        var id = await AssetIdAsync(w, name, w.ProjectId);
        return (w, id, new LinkAssetFacts(id, name, w.ProjectId, "Relational", "race-scope", "UsernamePassword"));
    }

    /// <summary>The number of Pending or Approved link revisions of the tenant whose frozen pair differs from their Credential asset's current pair (must always be 0).</summary>
    private static async Task<int> MismatchedRevisionsAsync(Guid tenantId) =>
        await ScalarAsync<int>(
            @"SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions r INNER JOIN assets.Assets a ON a.AssetId = r.CredentialAssetId
              WHERE r.TenantId = @T AND r.Status IN (N'Pending', N'Approved') AND (r.CredentialTargetType <> a.CredentialTargetType OR r.CredentialScopeName <> a.CredentialScopeName);",
            ("@T", tenantId));

    /// <summary>Runs two actions released by one barrier and returns their labels; a deadlock victim is labelled DEADLOCK (a loser, never a winner).</summary>
    private static async Task<string[]> RaceAsync(Func<Task<string>> first, Func<Task<string>> second)
    {
        using var barrier = new Barrier(2);
        async Task<string> Run(Func<Task<string>> action)
        {
            barrier.SignalAndWait();
            try
            {
                return await action();
            }
            catch (ProjectConnectionLinkException ex)
            {
                return ex.Code;
            }
            catch (CredentialAssetLinkedException)
            {
                return "CREDENTIAL_ASSET_LINKED";
            }
            catch (Exception ex) when (ex is SqlException { Number: 1205 } || ex.InnerException is SqlException { Number: 1205 })
            {
                return "DEADLOCK";
            }
        }

        return await Task.WhenAll(Task.Run(() => Run(first)), Task.Run(() => Run(second)));
    }

    /// <summary>QA-P01 (request): a link REQUEST naming the asset races a change of the asset's pair. Exactly one wins: either the Pending revision is recorded and the pair change is refused (CREDENTIAL_ASSET_LINKED), or the pair changed first and the request is refused by the insert guard; never both, and no revision ever disagrees with its asset. Both orders must be seen only as outcomes, never as a mismatch.</summary>
    [Fact]
    public async Task Race_RequestAgainstPairChange_ExactlyOneWins_AndNoRevisionDisagreesWithItsAsset()
    {
        var outcomes = new Dictionary<string, int>();
        for (var i = 0; i < RaceIterations; i++)
        {
            var (w, _, facts) = await RaceWorldAsync("Race login");
            var request = new NewLinkRequest(w.TenantId, Guid.NewGuid(), Guid.NewGuid(), w.ConnectionId, w.ProjectId, w.UserId, facts, "All", Array.Empty<string>());

            var results = await RaceAsync(
                async () =>
                {
                    await LinkStore().CreateLinkAsync(request, CancellationToken.None);
                    return "REQUEST_RECORDED";
                },
                async () =>
                {
                    await BuildWriter(w.TenantId).UpsertCredentialPointerAsync("Race login", w.ProjectId, "Relational", "race-scope-changed", "UsernamePassword");
                    return "PAIR_CHANGED";
                });

            var requestWon = results[0] == "REQUEST_RECORDED";
            var changeWon = results[1] == "PAIR_CHANGED";
            Assert.True(requestWon ^ changeWon, "exactly one side must win: " + string.Join(" / ", results));
            Assert.Equal(0, await MismatchedRevisionsAsync(w.TenantId));
            var pending = await ScalarAsync<int>("SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions WHERE TenantId = @T AND Status = N'Pending';", ("@T", w.TenantId));
            Assert.Equal(requestWon ? 1 : 0, pending);
            var scope = await ScalarAsync<string>("SELECT CredentialScopeName FROM assets.Assets WHERE TenantId = @T AND Name = N'Race login';", ("@T", w.TenantId));
            Assert.Equal(changeWon ? "race-scope-changed" : "race-scope", scope);
            if (requestWon)
            {
                Assert.Equal("CREDENTIAL_ASSET_LINKED", results[1]);
            }
            else
            {
                Assert.Contains(results[0], new[] { "LINK_CHANGED", "LINK_TARGET_NOT_FOUND", "DEADLOCK" });
            }

            var key = requestWon ? "request first" : "change first";
            outcomes[key] = outcomes.GetValueOrDefault(key) + 1;
        }

        Assert.Equal(RaceIterations, outcomes.Values.Sum());
    }

    /// <summary>QA-P01 (approve): the approval of a Pending revision races a change of the asset's pair. The Pending revision already locks the asset, so the pair change loses every time (CREDENTIAL_ASSET_LINKED), the approval succeeds, the link points at an Approved revision and that revision's pair equals the asset's.</summary>
    [Fact]
    public async Task Race_ApproveAgainstPairChange_TheChangeAlwaysLoses_AndTheApprovedPairMatchesTheAsset()
    {
        for (var i = 0; i < RaceIterations; i++)
        {
            var (w, assetId, facts) = await RaceWorldAsync("Race login");
            var linkId = Guid.NewGuid();
            var revisionId = Guid.NewGuid();
            await LinkStore().CreateLinkAsync(new NewLinkRequest(w.TenantId, linkId, revisionId, w.ConnectionId, w.ProjectId, w.UserId, facts, "All", Array.Empty<string>()), CancellationToken.None);

            var results = await RaceAsync(
                async () =>
                {
                    await LinkStore().ApproveAsync(w.TenantId, revisionId, w.CheckerId, null, null, _ => null, CancellationToken.None);
                    return "APPROVED";
                },
                async () =>
                {
                    await BuildWriter(w.TenantId).UpsertCredentialPointerAsync("Race login", w.ProjectId, "Relational", "race-scope-changed", "UsernamePassword");
                    return "PAIR_CHANGED";
                });

            Assert.Equal(new[] { "APPROVED", "CREDENTIAL_ASSET_LINKED" }, results);
            Assert.Equal(0, await MismatchedRevisionsAsync(w.TenantId));
            Assert.Equal(revisionId, await ScalarAsync<Guid>("SELECT ApprovedRevisionId FROM connectors.ProjectConnectionLinks WHERE LinkId = @L;", ("@L", linkId)));
            Assert.Equal("race-scope", await ScalarAsync<string>("SELECT CredentialScopeName FROM assets.Assets WHERE AssetId = @A;", ("@A", assetId)));
        }
    }

    /// <summary>The management reader returns the kind of a Credential asset (never a value) and nothing for other types.</summary>
    [Fact]
    public async Task ManagementReader_ReturnsTheKind()
    {
        var w = await SeedAsync();
        var writer = BuildWriter(w.TenantId);
        await writer.CreateCredentialPointerAsync("Shown", null, "Mailbox", "shown-scope", "Microsoft365App");
        await writer.UpsertTextAsync("Note", null, "x");

        var rows = await new EfAssetManagementReader(TestSupport.BuildTenantScopedContext(w.TenantId)).ListAssetsAsync();

        Assert.Equal("Microsoft365App", rows.Single(r => r.Name == "Shown").CredentialKind);
        Assert.Null(rows.Single(r => r.Name == "Note").CredentialKind);
    }
}
