// File: DevDocumentReadCommandTests.cs
// The development-only --dev-read-document switch of the Runner host (build-pdf-document-reading) on the real composed container and the real test database:
// in Development it stores the PDF as an encrypted artifact of an existing run (tenant and project from the run's own records), reads it through the
// document runtime and succeeds; it is refused outside Development, for a run that does not exist, for a file that is not a PDF, and when no Documents tool
// exists; and what it logs holds counts and codes only, never page text or metadata values.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of the development-only PDF try-out switch.</summary>
public sealed class DevDocumentReadCommandTests
{
    private sealed class FakeEnvironment : IHostEnvironment
    {
        public FakeEnvironment(string name) => EnvironmentName = name;

        public string EnvironmentName { get; set; }

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private static async Task<DefinitionRig> RigAsync(string environment, bool withConnectionString = true, AgentInvokeTestSupport.World? world = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(withConnectionString ? new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString() } : new Dictionary<string, string?>()).Build();
        var rig = await DefinitionRig.CreateAsync(
            (c, _) => LoopbackServer.WriteAsync(c, 200, "application/json", "{}"),
            replace: services =>
            {
                services.AddSingleton<IHostEnvironment>(new FakeEnvironment(environment));
                services.AddSingleton<IConfiguration>(configuration);
            },
            existingWorld: world);
        await ReadDocumentRuntimeTests.RegisterDocumentsCatalogAsync(rig.Provider);
        return rig;
    }

    private static string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), "dev-read-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>In Development, with a Documents tool present, the file is stored as the run's artifact and read; the artifact row carries the run's tenant, project and run.</summary>
    [Fact]
    public async Task Development_StoresAndReads_TheDocument()
    {
        await using var rig = await RigAsync("Development");
        await ReadDocumentRuntimeTests.CreateDocumentToolAsync(rig.World, rig.Provider);
        var path = WriteTemp(TestPdfBuilder.Invoice(new PdfBuildOptions { Title = "DEVLEAK-TITLE" }));
        try
        {
            var before = await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId));

            var exit = await DevDocumentReadCommand.RunAsync(rig.Provider, new[] { DevDocumentReadCommand.FileSwitch + path, "--run=" + rig.RunId });

            Assert.Equal(0, exit);
            Assert.Equal(int.Parse(before) + 1, int.Parse(await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId))));
            Assert.Equal(rig.ProjectId.ToString(), await ScalarAsync("SELECT TOP 1 CONVERT(NVARCHAR(40), ProjectId) FROM artifacts.Artifacts WHERE RunId = @R ORDER BY CreatedAt DESC", ("@R", rig.RunId)), ignoreCase: true);
            var logs = string.Join('\n', rig.Logs.Lines);
            Assert.Contains("read_document status OK", logs, StringComparison.Ordinal);
            Assert.DoesNotContain("Acme Supplies", logs, StringComparison.Ordinal);
            Assert.DoesNotContain("DEVLEAK", logs, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Outside Development, for an unknown run, for a non-PDF file, for a missing file and with no Documents tool, the switch refuses with exit code 2 and stores nothing.</summary>
    [Fact]
    public async Task Refusals_ExitWithTwo_AndStoreNothing()
    {
        await using var production = await RigAsync("Production");
        await ReadDocumentRuntimeTests.CreateDocumentToolAsync(production.World, production.Provider);
        var pdf = WriteTemp(TestPdfBuilder.Invoice());
        var html = WriteTemp(System.Text.Encoding.ASCII.GetBytes("<html></html>"));
        try
        {
            Assert.Equal(2, await DevDocumentReadCommand.RunAsync(production.Provider, new[] { DevDocumentReadCommand.FileSwitch + pdf, "--run=" + production.RunId }));

            await using var development = await RigAsync("Development");
            await ReadDocumentRuntimeTests.CreateDocumentToolAsync(development.World, development.Provider);
            Assert.Equal(2, await DevDocumentReadCommand.RunAsync(development.Provider, new[] { DevDocumentReadCommand.FileSwitch + pdf, "--run=" + Guid.NewGuid() }));
            Assert.Equal(2, await DevDocumentReadCommand.RunAsync(development.Provider, new[] { DevDocumentReadCommand.FileSwitch + html, "--run=" + development.RunId }));
            Assert.Equal(2, await DevDocumentReadCommand.RunAsync(development.Provider, new[] { DevDocumentReadCommand.FileSwitch + pdf + ".missing", "--run=" + development.RunId }));
            Assert.Equal(2, await DevDocumentReadCommand.RunAsync(development.Provider, new[] { DevDocumentReadCommand.FileSwitch + pdf, "--run=not-a-guid" }));
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", development.RunId)));

            // "No Documents tool exists" is a whole-tenant fact, so this one runs in Test Isolation, which holds nothing else, under its lock.
            await using var isolation = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
            await using var noTool = await RigAsync("Development", world: await AgentInvokeTestSupport.CreateLockedWorldAsync(isolation));
            Assert.Equal(2, await DevDocumentReadCommand.RunAsync(noTool.Provider, new[] { DevDocumentReadCommand.FileSwitch + pdf, "--run=" + noTool.RunId }));
            Assert.Equal("0", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", noTool.RunId)));
        }
        finally
        {
            File.Delete(pdf);
            File.Delete(html);
        }
    }

    /// <summary>With no ConnectionStrings:AgentRunner configured the switch has no default database to fall back to: it logs an error, exits with code 2 and stores nothing (it never reaches for AgentPlatformDev).</summary>
    [Fact]
    public async Task NoConnectionString_ExitsWithTwo_AndNeverFallsBackToADefaultDatabase()
    {
        await using var rig = await RigAsync("Development", withConnectionString: false);
        await ReadDocumentRuntimeTests.CreateDocumentToolAsync(rig.World, rig.Provider);
        var path = WriteTemp(TestPdfBuilder.Invoice());
        try
        {
            var exit = await DevDocumentReadCommand.RunAsync(rig.Provider, new[] { DevDocumentReadCommand.FileSwitch + path, "--run=" + rig.RunId });

            Assert.Equal(2, exit);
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
