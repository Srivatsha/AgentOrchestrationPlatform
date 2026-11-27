// File: ObjectKindIntrospectionLiveTests.cs
// LIVE proof of D2 (project connections part b): the REAL SQL Server introspection reports a table as table, a plain view as view and a view with a clustered index as indexedView, and the
// proposal builder writes the matching objectKind on each readTable operation (display metadata only). The test runs against the shared platform TEST database named by
// AGENTPLATFORM_TEST_DATABASE (never AgentPlatformDev; TestDatabase refuses it), in its OWN schema created here (the name sorts first, so the introspection bounds never cut it) and dropped
// afterwards. No database is created or dropped. It uses the Windows identity of the test run and the provider without a platform fingerprint (a host that holds no platform database).

using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.Application.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Introspection of tables, views and indexed views on a real SQL Server.</summary>
public sealed class ObjectKindIntrospectionLiveTests
{
    /// <summary>D2: table, view and indexed view are told apart by the real introspection query, and the proposal carries objectKind.</summary>
    [LiveFact]
    public async Task Introspection_ReportsTableViewAndIndexedView_AndTheProposalCarriesObjectKind()
    {
        var schema = "a0_b2a_" + Guid.NewGuid().ToString("N")[..10];
        var database = TestDatabase.Name;
        await LiveSql.ExecAsync(database, $"CREATE SCHEMA [{schema}];");
        try
        {
            await LiveSql.ExecAsync(database, $"CREATE TABLE [{schema}].[orders] (Id int NOT NULL PRIMARY KEY, Name varchar(20) NULL);");
            await LiveSql.ExecAsync(database, $"CREATE VIEW [{schema}].[orders_plain] AS SELECT Id, Name FROM [{schema}].[orders];");
            await LiveSql.ExecAsync(database, $"CREATE VIEW [{schema}].[orders_indexed] WITH SCHEMABINDING AS SELECT Id, Name FROM [{schema}].[orders];");
            await LiveSql.ExecAsync(database, $"SET ARITHABORT ON; CREATE UNIQUE CLUSTERED INDEX [ux_orders_indexed] ON [{schema}].[orders_indexed] (Id);");

            var result = await IntrospectAsync(database);

            Assert.True(result.IsOk, result.ErrorCode);
            var mine = result.Objects.Where(o => o.Schema == schema).ToDictionary(o => o.Name);
            Assert.Equal(3, mine.Count);
            Assert.Equal((IntrospectedObjectKinds.Table, false), (mine["orders"].EffectiveKind, mine["orders"].IsView));
            Assert.Equal((IntrospectedObjectKinds.View, true), (mine["orders_plain"].EffectiveKind, mine["orders_plain"].IsView));
            Assert.Equal((IntrospectedObjectKinds.IndexedView, true), (mine["orders_indexed"].EffectiveKind, mine["orders_indexed"].IsView));

            var proposal = IntrospectionProposalBuilder.Build(new IntrospectionResult(mine.Values.ToList(), false, null, null), 2 * 1024 * 1024);
            using var document = JsonDocument.Parse(proposal.ManifestJson);
            var kinds = document.RootElement.GetProperty("operations").EnumerateArray().ToDictionary(o => o.GetProperty("object").GetProperty("name").GetString()!, o => o.GetProperty("objectKind").GetString());
            Assert.Equal("table", kinds["orders"]);
            Assert.Equal("view", kinds["orders_plain"]);
            Assert.Equal("indexedView", kinds["orders_indexed"]);
            Assert.True(RelationalManifestParser.Parse(proposal.ManifestJson, new HashSet<string> { "SqlServer" }).IsValid);
        }
        finally
        {
            await TryAsync(database, $"DROP VIEW IF EXISTS [{schema}].[orders_indexed];");
            await TryAsync(database, $"DROP VIEW IF EXISTS [{schema}].[orders_plain];");
            await TryAsync(database, $"DROP TABLE IF EXISTS [{schema}].[orders];");
            await TryAsync(database, $"DROP SCHEMA IF EXISTS [{schema}];");
        }
    }

    /// <summary>Runs the real provider's introspection with the test run's Windows identity.</summary>
    private static async Task<IntrospectionResult> IntrospectAsync(string database)
    {
        var details = new ConnectionDetails(@"localhost\SRI", 1433, database, EncryptMode.Optional, true, true);
        using var login = DatabaseLogin.IntegratedSecurity();
        var provider = new SqlServerRelationalProvider(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver());
        var context = new RelationalCallContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), details, login, new RelationalExecutionLimits(1000, RelationalLimits.DefaultMaxBytes, 30), new DatabaseTargetPolicy(new RelationalEngineOptions(), "Development"));
        return await provider.IntrospectAsync(new IntrospectionRequest(context, new IntrospectionBounds()), default);
    }

    /// <summary>Runs a cleanup batch; a failure is swallowed so the original assertion is the one reported.</summary>
    private static async Task TryAsync(string database, string sql)
    {
        try
        {
            await LiveSql.ExecAsync(database, sql);
        }
        catch (Exception)
        {
            // Best-effort cleanup of this test's own objects.
        }
    }
}
