// File: DevTableReadCommandTests.cs
// The development-only --dev-read-table switch of the Runner host (build-tabular-file-reading T3, control TF-C22) on the real composed container and the real test database: in Development it
// stores the file as an encrypted octet-stream artifact of an existing run (tenant and project from the run's own records), reads it through the file.read_table executor and succeeds; it is
// refused outside Development (exact name), for a run that does not exist, for a missing file, for bad arguments and with no connection string; an unreadable file is exit 1 with its code; and
// what it logs holds counts and codes only: never the path, the file name, a header, a sheet name or a value. The audit is a recording fake (the rig composes no platform audit).
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.Text;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of the development-only table try-out switch.</summary>
public sealed class DevTableReadCommandTests
{
    private sealed class FakeEnvironment : IHostEnvironment
    {
        public FakeEnvironment(string name) => EnvironmentName = name;

        public string EnvironmentName { get; set; }

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class RecordingAudit : ITableReadAudit
    {
        public ConcurrentBag<TableReadAuditRecord> Records { get; } = new();

        public Task RecordAsync(TableReadAuditRecord record, bool required, CancellationToken cancellationToken)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    private static async Task<(DefinitionRig Rig, RecordingAudit Audit)> RigAsync(string environment, bool withConnectionString = true)
    {
        var audit = new RecordingAudit();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(withConnectionString ? new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString() } : new Dictionary<string, string?>()).Build();
        var rig = await DefinitionRig.CreateAsync(
            (c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"),
            replace: services =>
            {
                services.AddSingleton<IHostEnvironment>(new FakeEnvironment(environment));
                services.AddSingleton<IConfiguration>(configuration);
                services.AddSingleton<ITableReadAudit>(audit);
            });
        return (rig, audit);
    }

    private static string WriteTemp(byte[] bytes, string name = "dev-table-")
    {
        var path = Path.Combine(Path.GetTempPath(), name + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static byte[] Csv(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>In Development the file is stored as the run's octet-stream artifact and read; the artifact row carries the run's tenant, project and run; an audit record is written.</summary>
    [Fact]
    public async Task Development_StoresAndReads_TheTable()
    {
        var (rig, audit) = await RigAsync("Development");
        await using var _ = rig;
        var path = WriteTemp(Csv("DEVLEAK-HEADER,Amount\nDEVLEAK-VALUE,10\nsecond,20\n"), "DEVLEAK-NAME-");
        try
        {
            var before = int.Parse(await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId)));

            var exit = await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + rig.RunId, "--header-row=1" });

            Assert.Equal(0, exit);
            Assert.Equal(before + 1, int.Parse(await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId))));
            Assert.Equal(rig.ProjectId.ToString(), await ScalarAsync("SELECT TOP 1 CONVERT(NVARCHAR(40), ProjectId) FROM artifacts.Artifacts WHERE RunId = @R ORDER BY CreatedAt DESC", ("@R", rig.RunId)), ignoreCase: true);
            Assert.Equal("application/octet-stream", await ScalarAsync("SELECT TOP 1 ContentType FROM artifacts.Artifacts WHERE RunId = @R ORDER BY CreatedAt DESC", ("@R", rig.RunId)));
            var record = Assert.Single(audit.Records);
            Assert.Null(record.ReasonCode);
            var logs = string.Join('\n', rig.Logs.Lines);
            Assert.Contains("file.read_table succeeded", logs, StringComparison.Ordinal);
            Assert.Contains("2 row(s)", logs, StringComparison.Ordinal);
            Assert.DoesNotContain("DEVLEAK", logs, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.GetFileName(path), logs, StringComparison.Ordinal);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), logs, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A file the reader cannot use (a binary blob that is not a table) is exit 1 with only the code logged.</summary>
    [Fact]
    public async Task UnreadableFile_ExitsWithOne_AndLogsOnlyTheCode()
    {
        var (rig, _) = await RigAsync("Development");
        await using var _ = rig;
        var path = WriteTemp(Csv("a,b\n\"unterminated-DEVLEAK,1\n"));
        try
        {
            var exit = await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + rig.RunId, "--sheet=SHEETLEAK" });

            Assert.Equal(1, exit);
            var logs = string.Join('\n', rig.Logs.Lines);
            Assert.Contains("file.read_table refused or failed with", logs, StringComparison.Ordinal);
            Assert.DoesNotContain("DEVLEAK", logs, StringComparison.Ordinal);
            Assert.DoesNotContain("SHEETLEAK", logs, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>TF-C22: outside exact "Development" (also a different case), for an unknown run, a missing file and bad arguments, the switch exits with 2 and stores nothing.</summary>
    [Fact]
    public async Task Refusals_ExitWithTwo_AndStoreNothing()
    {
        var path = WriteTemp(Csv("a,b\n1,2\n"));
        try
        {
            foreach (var name in new[] { "Production", "development", "Staging" })
            {
                var (other, _) = await RigAsync(name);
                await using var __ = other;
                Assert.Equal(2, await DevTableReadCommand.RunAsync(other.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + other.RunId }));
                Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", other.RunId)));
            }

            var (rig, _) = await RigAsync("Development");
            await using var _ = rig;
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + Guid.NewGuid() }));
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path + ".missing", "--run=" + rig.RunId }));
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=not-a-guid" }));
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path }));
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + rig.RunId, "--header-row=abc" }));
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + rig.RunId, "--header-row=101" }));
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>A file over 16 MiB is exit 2 and stores nothing.</summary>
    [Fact]
    public async Task OversizeFile_ExitsWithTwo()
    {
        var (rig, _) = await RigAsync("Development");
        await using var _ = rig;
        var path = WriteTemp(new byte[16 * 1024 * 1024 + 1]);
        try
        {
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + rig.RunId }));
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>With no ConnectionStrings:AgentRunner the switch has no default database: error, exit 2, nothing stored, AgentPlatformDev never named.</summary>
    [Fact]
    public async Task NoConnectionString_ExitsWithTwo_AndNeverFallsBackToADefaultDatabase()
    {
        var (rig, _) = await RigAsync("Development", withConnectionString: false);
        await using var _ = rig;
        var path = WriteTemp(Csv("a,b\n1,2\n"));
        try
        {
            Assert.Equal(2, await DevTableReadCommand.RunAsync(rig.Provider, new[] { DevTableReadCommand.FileSwitch + path, "--run=" + rig.RunId }));
            var logs = string.Join('\n', rig.Logs.Lines);
            Assert.Contains("never falls back to a default database", logs, StringComparison.Ordinal);
            Assert.DoesNotContain("AgentPlatformDev", logs, StringComparison.Ordinal);
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId)));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
