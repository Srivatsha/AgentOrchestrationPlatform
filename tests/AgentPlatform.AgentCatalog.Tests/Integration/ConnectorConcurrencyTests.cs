// File: ConnectorConcurrencyTests.cs
// Gated concurrency tests of the connector framework's maker-checker steps over the real services and the real database (build-connector-framework
// review, Q3; controls C5 and C29). Each race starts both callers behind a Barrier(2), so they reach the store at the same moment, and runs 20 times on
// FRESH drafts: exactly one caller wins, the loser gets AgentCatalogConflictException, the end state is the winner's. The stale-token cases give both
// racers a token made stale by a third save: both must get a conflict and the status must stay Draft.

using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorServiceSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Publish, activation and test-request races, gated and repeated.</summary>
public sealed class ConnectorConcurrencyTests : SettingsTenantTests
{
    private const int Iterations = 20;

    private static async Task<string> TextAsync(string sql, Guid id)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@I", id);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static Task<string> StatusAsync(Guid versionId) =>
        TextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @I;", versionId);

    private static Task<string> RevisionStatusAsync(Guid revisionId) =>
        TextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @I;", revisionId);

    /// <summary>Runs two callers released together by a barrier and returns who won (true) and who got a conflict (false); any other exception fails the test.</summary>
    private static async Task<bool[]> RaceAsync(Func<Task> call)
    {
        using var gate = new Barrier(2);
        return await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            gate.SignalAndWait();
            try
            {
                await call();
                return true;
            }
            catch (AgentCatalogConflictException)
            {
                return false;
            }
        })));
    }

    /// <summary>Lets a test act between the service's reads and the store's locked activation: runs <see cref="Before"/> just before ActivateRevisionAsync reaches the store.</summary>
    public class BeforeActivateProxy : System.Reflection.DispatchProxy
    {
        /// <summary>The real store.</summary>
        public AgentPlatform.AgentCatalog.Application.Connectors.IConnectionStore Inner { get; set; } = null!;

        /// <summary>What to do first.</summary>
        public Func<Task> Before { get; set; } = () => Task.CompletedTask;

        /// <inheritdoc/>
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "ActivateRevisionAsync")
            {
                Before().GetAwaiter().GetResult();
            }

            try
            {
                return targetMethod.Invoke(Inner, args);
            }
            catch (System.Reflection.TargetInvocationException ex)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException!).Throw();
                throw;
            }
        }
    }

    /// <summary>S15: the connection is archived AFTER the service read it and BEFORE the store's locked activation (a stale read). The activation is still refused with a conflict, because the archived check runs inside the store's lock, the revision stays a Draft and the connection gets no active revision.</summary>
    [Fact]
    public async Task Activation_RefusesAConnectionArchivedAfterTheServiceRead()
    {
        var (tenant, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("a"), string.Empty, Revision(), default);
        var token = (await checker.Connections.GetRevisionAsync(created.RevisionId, default)).RowVersion;

        var real = new AgentPlatform.AgentCatalog.Infrastructure.Persistence.SqlConnectionStore(ConnectionString);
        var proxy = System.Reflection.DispatchProxy.Create<AgentPlatform.AgentCatalog.Application.Connectors.IConnectionStore, BeforeActivateProxy>();
        var control = (BeforeActivateProxy)(object)proxy;
        control.Inner = real;
        control.Before = () => maker.Connections.ArchiveAsync(created.ConnectionId, default);
        var guard = GuardFor(tenant, checker.UserId, ConnectorAdminCodes);
        var service = new AgentPlatform.AgentCatalog.Application.Connectors.ConnectionService(
            proxy, Policy, guard, Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentPlatform.AgentCatalog.Application.Connectors.ConnectionService>.Instance);

        await Assert.ThrowsAsync<AgentCatalogConflictException>(() => service.ActivateRevisionAsync(created.RevisionId, token, default));

        Assert.Equal("Draft", await RevisionStatusAsync(created.RevisionId));
        Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM connectors.Connections WHERE ConnectionId = @C AND ActiveRevisionId IS NOT NULL;", ("@C", created.ConnectionId)));
    }

    /// <summary>C5: two publishes of one definition version with one valid token, released together, 20 times on fresh drafts: exactly one wins and the version is Published each time.</summary>
    [Fact]
    public async Task DefinitionPublish_ExactlyOneWinner_Repeated()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        for (var i = 0; i < Iterations; i++)
        {
            var created = await CreateDefinitionAsync(maker);
            var token = await TokenAsync(checker, created.DefinitionVersionId);

            var outcomes = await RaceAsync(() => checker.Definitions.PublishAsync(created.DefinitionVersionId, token, default));

            Assert.Equal(1, outcomes.Count(won => won));
            Assert.Equal("Published", await StatusAsync(created.DefinitionVersionId));
        }
    }

    /// <summary>C5: both racers hold a token that a third save made stale: both are refused with a conflict and the version stays Draft.</summary>
    [Fact]
    public async Task DefinitionPublish_StaleTokenOnBothRacers_BothConflict()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        for (var i = 0; i < Iterations; i++)
        {
            var created = await CreateDefinitionAsync(maker);
            var stale = await TokenAsync(checker, created.DefinitionVersionId);
            await maker.Definitions.SaveDraftAsync(created.DefinitionId, Manifest(m => m["version"] = "9.0." + i), default);

            var outcomes = await RaceAsync(() => checker.Definitions.PublishAsync(created.DefinitionVersionId, stale, default));

            Assert.Equal(new[] { false, false }, outcomes);
            Assert.Equal("Draft", await StatusAsync(created.DefinitionVersionId));
        }
    }

    /// <summary>C5: two activations of one connection revision with one valid token, released together, 20 times on fresh drafts: exactly one wins and the revision is Active each time.</summary>
    [Fact]
    public async Task RevisionActivation_ExactlyOneWinner_Repeated()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        for (var i = 0; i < Iterations; i++)
        {
            var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("g"), string.Empty, Revision(), default);
            var token = (await checker.Connections.GetRevisionAsync(created.RevisionId, default)).RowVersion;

            var outcomes = await RaceAsync(() => checker.Connections.ActivateRevisionAsync(created.RevisionId, token, default));

            Assert.Equal(1, outcomes.Count(won => won));
            Assert.Equal("Active", await RevisionStatusAsync(created.RevisionId));
        }
    }

    /// <summary>C5: both activators hold a token a third save made stale: both conflict and the revision stays Draft.</summary>
    [Fact]
    public async Task RevisionActivation_StaleTokenOnBothRacers_BothConflict()
    {
        var (_, maker, checker) = await NewTenantAsync(HeldTenant);
        var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
        for (var i = 0; i < Iterations; i++)
        {
            var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("s"), string.Empty, Revision(), default);
            var stale = (await checker.Connections.GetRevisionAsync(created.RevisionId, default)).RowVersion;
            await maker.Connections.SaveDraftRevisionAsync(created.ConnectionId, Revision(baseUrl: "https://" + AllowedHost + "/stale-" + i), default);

            var outcomes = await RaceAsync(() => checker.Connections.ActivateRevisionAsync(created.RevisionId, stale, default));

            Assert.Equal(new[] { false, false }, outcomes);
            Assert.Equal("Draft", await RevisionStatusAsync(created.RevisionId));
        }
    }

    /// <summary>C29: two test requests for one connection, released together, 20 times on fresh connections: exactly one open row each time and the loser gets a conflict.</summary>
    [Fact]
    public async Task TestRequest_ExactlyOneOpenRow_Repeated()
    {
        for (var i = 0; i < Iterations; i++)
        {
            // The held tenant's test requests are cleared every round: the per-tenant limit of ten test requests a minute would otherwise stop the eleventh round.
            await ClearLimitRowsAsync();
            var (_, maker, checker) = await NewTenantAsync(HeldTenant);
            var (definitionId, _) = await PublishedDefinitionAsync(maker, checker);
            var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("t"), string.Empty, Revision(), default);

            var outcomes = await RaceAsync(() => maker.Connections.RequestTestAsync(created.ConnectionId, null, default));

            Assert.Equal(1, outcomes.Count(won => won));
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C AND Status IN (N'Pending', N'Running');", ("@C", created.ConnectionId)));
        }
    }
}
