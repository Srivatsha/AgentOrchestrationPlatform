// File: DemoLabProofTests.cs
// The DEMO-LAB PROOF of the Relational engine (owner scope item 5; threat model E3, section 7 [LAB]): a real approved query and a describe-schema call run through the REAL
// engine path (RelationalToolRuntime, the real SqlServerRelationalProvider, the real allow-list validator, the real SQL details reader over real platform rows, the real
// resolver and limiter) against the lab's own ERP schema, with a read-only SQL login (db_datareader plus db_denydatawriter, created by the lab seeder) served by the
// TEST-ONLY login source. The database is the throwaway DemoLabErpTest_Rel on .\SRI, created here, seeded with the lab's own seeder (dotnet run --project demo-lab/erp-db),
// and DROPPED in a finally block together with its login. The login name is demolab_reader_test_rel (the seeder only accepts demolab_reader or demolab_reader_test_<suffix>);
// the real demolab_reader login, the DemoLabErp database and every other database are never touched: the connection string handed to the seeder is verified to name
// DemoLabErpTest_Rel before every run. The test is SKIPPED, with a clear reason, when SQL admin rights or the lab project are missing (never silently green).

using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.Runtime;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using AgentPlatform.RelationalEngine.Tests.Validation;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>A fact skipped, with a clear reason, unless SQL admin rights and the lab seeder project are available.</summary>
public sealed class DemoLabFactAttribute : FactAttribute
{
    /// <summary>Sets the skip reason when the lab proof cannot run.</summary>
    public DemoLabFactAttribute()
    {
        if (LiveSql.RequireLive)
        {
            return; // AGENTPLATFORM_REQUIRE_LIVE=1: never skip, the test runs and fails if the lab cannot be built
        }

        if (LiveSql.UnavailableReason is { } reason)
        {
            Skip = "DEMO-LAB PROOF SKIPPED: " + reason;
        }
        else if (!File.Exists(DemoLabProofTests.SeederProject()))
        {
            Skip = "DEMO-LAB PROOF SKIPPED: the lab seeder project demo-lab/erp-db was not found in this checkout";
        }
    }
}

/// <summary>The demo-lab proof against a throwaway lab database.</summary>
public sealed class DemoLabProofTests
{
    private const string LabDatabase = "DemoLabErpTest_Rel";
    private const string LabReader = "demolab_reader_test_rel";

    /// <summary>Finds the lab seeder project file in this checkout.</summary>
    /// <returns>The absolute path of AgentPlatform.DemoLab.ErpDb.csproj (it may not exist).</returns>
    public static string SeederProject()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory?.FullName ?? string.Empty, "demo-lab", "erp-db", "AgentPlatform.DemoLab.ErpDb.csproj");
    }

    private static string LabConnectionString => $@"Server=.\SRI;Database={LabDatabase};Trusted_Connection=True;TrustServerCertificate=True;Encrypt=Optional";

    /// <summary>Refuses to continue unless a connection string names exactly the throwaway lab database (checked before every seeder run).</summary>
    private static void AssertNamesTheThrowawayDatabase(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        Assert.Equal(LabDatabase, builder.InitialCatalog);
        Assert.NotEqual("DemoLabErp", builder.InitialCatalog, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("demolab_reader;", connectionString, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Runs the lab seeder tool as a child process with the given arguments and environment; fails the test with the tool's (secret-free) output when it fails.</summary>
    private static async Task RunSeederAsync(string password, string labRoot, params string[] arguments)
    {
        var connectionIndex = Array.IndexOf(arguments, "--connection");
        AssertNamesTheThrowawayDatabase(arguments[connectionIndex + 1]);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "run", "--project", SeederProject(), "--no-launch-profile", "--" }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DEMOLAB_READER_LOGIN"] = LabReader;
        start.Environment["DEMOLAB_READER_PASSWORD"] = password;
        start.Environment["DEMOLAB_ROOT"] = labRoot;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(300_000))
        {
            process.Kill(true);
            Assert.Fail("the lab seeder did not finish in five minutes");
        }

        Assert.True(process.ExitCode == 0, $"lab seeder '{arguments[0]}' exited {process.ExitCode}: {(await output).Replace(password, "***")} {(await error).Replace(password, "***")}");
    }

    private static async Task DropLabAsync()
    {
        await LiveSql.ExecAsync(
            "master",
            $@"DECLARE @sid int, @cmd varchar(20);
               DECLARE c CURSOR LOCAL FAST_FORWARD FOR SELECT session_id FROM sys.dm_exec_sessions WHERE login_name = N'{LabReader}' AND session_id <> @@SPID;
               OPEN c; FETCH NEXT FROM c INTO @sid;
               WHILE @@FETCH_STATUS = 0 BEGIN SET @cmd = 'KILL ' + CAST(@sid AS varchar(10)); EXEC(@cmd); FETCH NEXT FROM c INTO @sid; END
               CLOSE c; DEALLOCATE c;
               IF DB_ID(N'{LabDatabase}') IS NOT NULL BEGIN ALTER DATABASE [{LabDatabase}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{LabDatabase}]; END
               IF EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'{LabReader}') DROP LOGIN [{LabReader}];");
    }

    private static string Manifest()
    {
        var columns = new object[]
        {
            new { name = "PoNumber", type = "nvarchar" }, new { name = "VendorCode", type = "nvarchar" }, new { name = "LineNo", type = "int" }, new { name = "ItemCode", type = "nvarchar" },
            new { name = "QtyOrdered", type = "decimal" }, new { name = "UnitPrice", type = "decimal" }, new { name = "ReceiptNo", type = "nvarchar" }, new { name = "QtyReceived", type = "decimal" },
        };
        var manifest = new
        {
            manifestVersion = 1,
            engine = "Relational",
            provider = "SqlServer",
            version = "1.0.0",
            display = new { name = "Lab ERP", description = "Purchase orders of the demo lab", iconKey = "database" },
            auth = new { type = "databaseLogin" },
            operations = new object[]
            {
                new
                {
                    key = "po_lines_receipts", displayName = "PO with lines and receipts", description = "Look up one purchase order with its vendor, lines and goods receipts", kind = "approvedQuery",
                    sql = ReadOnlyStatementValidatorTests.LabPoQuery, parameters = new object[] { new { name = "po", type = "string", required = true, maxLength = 20 } }, columns,
                },
                new
                {
                    key = "describe_lab", displayName = "Describe the lab tables", description = "Describe the purchase order tables", kind = "describeSchema",
                    objects = new object[] { new { schema = "erp", name = "PurchaseOrders" }, new { schema = "erp", name = "PurchaseOrderLines" }, new { schema = "erp", name = "GoodsReceipts" } },
                },
                new
                {
                    key = "read_vendors", displayName = "Read vendors", description = "Read vendors without bank details", kind = "readTable", @object = new { schema = "erp", name = "Vendors" },
                    columns = new object[] { new { name = "VendorId", type = "int" }, new { name = "Code", type = "nvarchar" }, new { name = "Name", type = "nvarchar" }, new { name = "Iban", type = "nvarchar", sensitive = true } },
                    keyColumns = new[] { "VendorId" },
                },
            },
        };
        return JsonSerializer.Serialize(manifest);
    }

    /// <summary>The proof: the validator accepts the lab query, the approved query returns the PO with its lines and receipts (checked against an admin read of the same join), describe schema lists the declared lab tables only, a read-table call redacts the bank column, the lab reader login is read-only (no write warning), and the throwaway database and login are dropped afterwards.</summary>
    [DemoLabFact]
    public async Task ApprovedQueryAndDescribeSchemaRunThroughTheRealEngineOnTheLabSchema()
    {
        AssertNamesTheThrowawayDatabase(LabConnectionString);
        var password = LiveSql.NewPassword();
        var labRoot = Path.Combine(AppContext.BaseDirectory, "lab-root");
        Directory.CreateDirectory(labRoot);
        await DropLabAsync();
        try
        {
            await LiveSql.ExecAsync("master", $"CREATE DATABASE [{LabDatabase}];");
            await RunSeederAsync(password, labRoot, "seed", "--connection", LabConnectionString);
            await RunSeederAsync(password, labRoot, "readonly-login", "--connection", LabConnectionString);

            var verdict = new AllowListStatementValidator().Validate(ReadOnlyStatementValidatorTests.LabPoQuery, new[] { new RelationalParameterDeclaration("po", "string") }, Array.Empty<RelationalColumnDeclaration>());
            Assert.True(verdict.IsAccepted, $"{verdict.Code} at {verdict.Position}");

            var poNumber = await PoNumberWithReceiptsAsync();
            var expectedRows = await LiveSql.ScalarAsync(
                LabDatabase,
                @"SELECT COUNT(*) FROM erp.PurchaseOrders po JOIN erp.Vendors v ON v.VendorId = po.VendorId JOIN erp.PurchaseOrderLines pol ON pol.PoId = po.PoId
                  LEFT JOIN erp.GoodsReceiptLines grl ON grl.PoLineId = pol.PoLineId LEFT JOIN erp.GoodsReceipts gr ON gr.ReceiptId = grl.ReceiptId WHERE po.PoNumber = @po;",
                LiveSql.Text("@po", poNumber));
            Assert.True(expectedRows > 0);

            var details = new ConnectionDetails(@"localhost\SRI", 1433, LabDatabase, EncryptMode.Optional, true, true);
            var (seed, revision) = await PlatformSeed.CreateActiveAsync(details);
            var engine = new EngineRig("Development", Manifest());
            var realDetails = new SqlRelationalConnectionDetailsReader(PlatformSeed.ConnectionString);
            var pinned = engine.Connections.Connections[(engine.TenantA, engine.ConnectionId)];
            engine.Connections.Connections[(seed.TenantId, seed.ConnectionId)] =
                new AgentPlatform.AgentCatalog.Application.Connectors.ConnectionDetail(
                    pinned.Connection with { ConnectionId = seed.ConnectionId, ActiveRevisionId = revision }, new[] { pinned.Revisions[0] with { ConnectionId = seed.ConnectionId, RevisionId = revision } });
            engine.Definitions.Versions[(seed.TenantId, engine.DefinitionVersionId)] = engine.Definitions.Versions[(engine.TenantA, engine.DefinitionVersionId)];
            var policy = new DatabaseTargetPolicy(new RelationalEngineOptions { AllowedServers = new List<string> { "localhost" } }, "Development");
            var logins = new TestSqlLoginSource(() => DatabaseLogin.SqlPassword(LabReader, password, "lab-1"));
            var provider = new SqlServerRelationalProvider();
            var registry = new RelationalProviderRegistry(new IRelationalProvider[] { provider });
            var resolver = new RelationalConnectionResolver(realDetails, logins, policy);
            var runtime = new RelationalToolRuntime(
                engine.Definitions, engine.Connections, registry, new AllowListStatementValidator(), resolver, engine.Sink, engine.Recorder, engine.Attribution,
                new ConnectionConcurrencyLimiter(4, TimeSpan.FromSeconds(1)), Options.Create(new RelationalEngineOptions { AllowedServers = new List<string> { "localhost" } }),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<RelationalToolRuntime>.Instance);

            var query = await runtime.RunAsync(engine.Call("po_lines_receipts", JsonSerializer.Serialize(new { po = poNumber }), tenant: seed.TenantId, connection: seed.ConnectionId), default);
            var describe = await runtime.RunAsync(engine.Call("describe_lab", "{}", tenant: seed.TenantId, connection: seed.ConnectionId), default);
            var vendors = await runtime.RunAsync(engine.Call("read_vendors", "{\"limit\":3}", tenant: seed.TenantId, connection: seed.ConnectionId), default);
            var unknown = await runtime.RunAsync(engine.Call("po_lines_receipts", JsonSerializer.Serialize(new { po = "NO-SUCH-PO" }), tenant: seed.TenantId, connection: seed.ConnectionId), default);

            Assert.True(query.IsOk, query.ErrorCode);
            using (var document = JsonDocument.Parse(query.ResultJson!))
            {
                Assert.True(document.RootElement.GetProperty("untrusted").GetBoolean());
                Assert.Equal(expectedRows, document.RootElement.GetProperty("rowCount").GetInt32());
                var first = document.RootElement.GetProperty("records")[0];
                Assert.Equal(poNumber, first.GetProperty("PoNumber").GetString());
                Assert.True(first.GetProperty("LineNo").GetInt32() >= 1);
                Assert.False(string.IsNullOrEmpty(first.GetProperty("VendorCode").GetString()));
                Assert.True(first.GetProperty("QtyOrdered").GetDecimal() > 0);
            }

            Assert.True(describe.IsOk, describe.ErrorCode);
            using (var document = JsonDocument.Parse(describe.ResultJson!))
            {
                var names = document.RootElement.GetProperty("records").EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToArray();
                Assert.Equal(new[] { "PurchaseOrders", "PurchaseOrderLines", "GoodsReceipts" }, names);
                Assert.All(document.RootElement.GetProperty("records").EnumerateArray(), r => Assert.True(r.GetProperty("found").GetBoolean()));
                Assert.DoesNotContain("Vendors", describe.ResultJson!, StringComparison.Ordinal);
                Assert.DoesNotContain("Iban", describe.ResultJson!, StringComparison.Ordinal);
            }

            Assert.True(vendors.IsOk, vendors.ErrorCode);
            using (var document = JsonDocument.Parse(vendors.ResultJson!))
            {
                Assert.Equal(3, document.RootElement.GetProperty("rowCount").GetInt32());
                Assert.All(document.RootElement.GetProperty("records").EnumerateArray(), r => Assert.Equal("[redacted]", r.GetProperty("Iban").GetString()));
            }

            Assert.True(await LiveSql.ScalarAsync(LabDatabase, "SELECT COUNT(*) FROM erp.Vendors WHERE Iban IS NOT NULL;") > 0);
            Assert.True(unknown.IsOk, unknown.ErrorCode);
            Assert.Contains("\"rowCount\":0", unknown.ResultJson, StringComparison.Ordinal);

            using var login = DatabaseLogin.SqlPassword(LabReader, password, "lab-1");
            var context = new RelationalCallContext(seed.TenantId, seed.ConnectionId, revision, details, login, new RelationalExecutionLimits(1, RelationalLimits.DefaultMaxBytes, 15), policy);
            var rights = await provider.ProbeWriteRightsAsync(context, default);
            var write = await provider.ExecuteReadAsync(
                new RelationalReadRequest(context, new ApprovedQueryOperation("INSERT erp.Vendors (VendorId) VALUES (999999); SELECT 1 AS One", Array.Empty<RelationalParameter>(), new[] { new RelationalColumnDeclaration("One", "int", false) })), default);
            Assert.True(rights.IsOk, rights.ErrorCode);
            Assert.Empty(rights.WarningCodes);
            Assert.Equal(RelationalErrorCodes.DbPermissionDenied, write.ErrorCode);
            Assert.Empty(logins.Requests.Where(r => r.TenantId != seed.TenantId));
        }
        finally
        {
            await DropLabAsync();
            if (Directory.Exists(labRoot))
            {
                Directory.Delete(labRoot, true);
            }
        }

        Assert.Equal(0, await LiveSql.ScalarAsync("master", "SELECT COUNT(*) FROM sys.databases WHERE name = N'DemoLabErpTest_Rel';"));
        Assert.Equal(0, await LiveSql.ScalarAsync("master", "SELECT COUNT(*) FROM sys.server_principals WHERE name = N'demolab_reader_test_rel';"));
    }

    private static async Task<string> PoNumberWithReceiptsAsync()
    {
        await using var connection = new SqlConnection(LiveSql.AdminConnectionString(LabDatabase));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP 1 po.PoNumber FROM erp.PurchaseOrders po WHERE EXISTS (SELECT 1 FROM erp.GoodsReceipts g WHERE g.PoId = po.PoId) ORDER BY po.PoId;";
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
