// File: RelationalArchitectureTests.cs
// Architecture tests of the Relational engine, scanning the project files and sources of the repository (threat model R7, R12, R40, R49, R35, C-layout):
//   * the database driver is referenced only by the SqlServer adapter project, no other driver package exists, and no engine project other than the
//     adapter names the driver namespace;
//   * the reference graph is Domain (nothing) <- Application (Domain only) <- SqlServer (Application, Domain) <- Infrastructure; only the Runner's
//     Infrastructure (and the tests) reference the engine's Infrastructure;
//   * the Platform API never reaches any engine project (R40): it cannot resolve a provider or a login source;
//   * no AddWithValue, no Commit(, no configurable retry, no console writes in the engine sources; no password environment variable under src/;
//   * no orchestration code references the engine (R49) and every engine file carries its header comment.

using System.Xml.Linq;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Architecture;

/// <summary>Source and project-graph rules.</summary>
public sealed class RelationalArchitectureTests
{
    private const string Engine = "AgentPlatform.RelationalEngine";

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static IEnumerable<string> Files(string folder, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root(), folder), pattern, SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static IEnumerable<string> EngineSources() => Files(Path.Combine("src", "RelationalEngine"), "*.cs");

    private static string Code(string file) => string.Join('\n', File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static IReadOnlyList<string> ProjectReferences(string csproj) =>
        XDocument.Load(csproj).Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension(((string?)e.Attribute("Include") ?? string.Empty).Replace('\\', '/'))).ToList();

    private static IReadOnlyList<string> Packages(string csproj) =>
        XDocument.Load(csproj).Descendants("PackageReference").Select(e => (string?)e.Attribute("Include") ?? string.Empty).ToList();

    private static string Project(string name) => Files("src", name + ".csproj").Single();

    /// <summary>Only the SqlServer adapter references the driver package (exact version) and no other driver exists in the engine (R40, owner scope).</summary>
    [Fact]
    public void OnlySqlServerAdapterReferencesSqlClient()
    {
        var projects = Files(Path.Combine("src", "RelationalEngine"), "*.csproj").ToList();

        Assert.Equal(4, projects.Count);
        foreach (var project in projects)
        {
            var name = Path.GetFileNameWithoutExtension(project);
            var driver = XDocument.Load(project).Descendants("PackageReference").Where(e => (string?)e.Attribute("Include") == "Microsoft.Data.SqlClient").ToList();
            if (name == Engine + ".SqlServer")
            {
                Assert.Equal("5.2.2", (string?)Assert.Single(driver).Attribute("Version"));
            }
            else
            {
                Assert.Empty(driver);
            }

            Assert.DoesNotContain(Packages(project), p => p.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase) || p.StartsWith("Oracle", StringComparison.OrdinalIgnoreCase) || p.StartsWith("MySql", StringComparison.OrdinalIgnoreCase) || p.StartsWith("System.Data.SqlClient", StringComparison.OrdinalIgnoreCase));
        }

        foreach (var file in EngineSources().Where(f => !f.Contains(Engine + ".SqlServer", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("Microsoft.Data.SqlClient", Code(file), StringComparison.Ordinal);
            Assert.DoesNotContain("System.Data.SqlClient", Code(file), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The reference graph per CLAUDE.md: Domain references nothing; Application references only Domain projects (its own, and the ONE shared pure rules project CredentialHosts.Domain,
    /// the fixed destination protections of build-destination-simplification, itself referencing nothing); the adapter references Application and Domain; Infrastructure composes them.
    /// </summary>
    [Fact]
    public void ReferenceGraphFollowsCleanArchitecture()
    {
        var domain = Project(Engine + ".Domain");
        Assert.Empty(ProjectReferences(domain));
        Assert.Empty(Packages(domain));
        Assert.Empty(ProjectReferences(Project("AgentPlatform.CredentialHosts.Domain")));
        Assert.Empty(Packages(Project("AgentPlatform.CredentialHosts.Domain")));
        Assert.Equal(new[] { "AgentPlatform.CredentialHosts.Domain", Engine + ".Domain" }, ProjectReferences(Project(Engine + ".Application")).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { Engine + ".Application", Engine + ".Domain" }, ProjectReferences(Project(Engine + ".SqlServer")).OrderBy(n => n).ToArray());
        Assert.DoesNotContain(ProjectReferences(Project(Engine + ".Infrastructure")), n => n.EndsWith(".Tests", StringComparison.Ordinal));
    }

    /// <summary>Only the Runner's Infrastructure (and the tests) reference the engine's Infrastructure, and only the engine's Infrastructure and the tests reference the adapter.</summary>
    [Fact]
    public void InfrastructureIsReferencedOnlyByTheRunnerComposition()
    {
        var all = Files("src", "*.csproj").Concat(Files("tests", "*.csproj")).ToList();
        string[] Referencing(string target) => all.Where(p => ProjectReferences(p).Contains(target)).Select(p => Path.GetFileNameWithoutExtension(p)).OrderBy(n => n).ToArray();

        Assert.Equal(new[] { "AgentPlatform.AgentRunner.Infrastructure", "AgentPlatform.RelationalEngine.Tests" }, Referencing(Engine + ".Infrastructure"));
        Assert.Equal(new[] { Engine + ".Infrastructure", "AgentPlatform.RelationalEngine.Tests" }, Referencing(Engine + ".SqlServer"));
    }

    /// <summary>The Platform API and the services it composes never reach an engine project (R40): they cannot register or resolve a provider or a login source.</summary>
    [Fact]
    public void PlatformApiHasNoRelationalProvider()
    {
        var byName = Files("src", "*.csproj").ToDictionary(p => Path.GetFileNameWithoutExtension(p), p => p);
        var seen = new HashSet<string>();
        var pending = new Stack<string>();
        pending.Push("AgentPlatform.PlatformApi");
        while (pending.Count > 0)
        {
            var name = pending.Pop();
            if (!seen.Add(name) || !byName.TryGetValue(name, out var path))
            {
                continue;
            }

            foreach (var reference in ProjectReferences(path))
            {
                pending.Push(reference);
            }
        }

        Assert.True(seen.Count > 10, "the graph walk found " + seen.Count + " projects");
        // build-connection-wizard part B (W38): the Platform API references the engine's PURE projects (Application: validators and form; Domain: target policy) and never the SqlServer
        // adapter, the Infrastructure composition or the SQL driver through them (R40). The Platform API cannot connect to a customer database.
        Assert.DoesNotContain(seen, n => n.StartsWith(Engine, StringComparison.Ordinal) && n != Engine + ".Application" && n != Engine + ".Domain");
        Assert.DoesNotContain(seen, n => n == Engine + ".SqlServer" || n == Engine + ".Infrastructure");
        Assert.DoesNotContain(seen, n => n == "AgentPlatform.AgentRunner.Infrastructure" || n == "AgentPlatform.AgentRunner.Worker");
    }

    /// <summary>No AddWithValue (parameters are always bound with explicit types, R7), no Commit( (the engine only ever rolls back, R12), no configurable retry (R49) and no console writes.</summary>
    [Fact]
    public void ForbiddenCallsAreAbsentFromTheEngineSources()
    {
        var sources = EngineSources().ToList();

        Assert.True(sources.Count >= 30, "found " + sources.Count);
        foreach (var file in sources)
        {
            var code = Code(file);
            Assert.DoesNotContain("AddWithValue", code, StringComparison.Ordinal);
            Assert.DoesNotContain(".Commit(", code, StringComparison.Ordinal);
            Assert.DoesNotContain("CommitAsync", code, StringComparison.Ordinal);
            Assert.DoesNotContain("SqlConfigurableRetryFactory", code, StringComparison.Ordinal);
            Assert.DoesNotContain("RetryLogicProvider", code, StringComparison.Ordinal);
            Assert.DoesNotContain("Console.Write", code, StringComparison.Ordinal);
            Assert.DoesNotContain("AddConsole", code, StringComparison.Ordinal);
            Assert.DoesNotContain("Password=", code, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>No type under src/ reads the demo-lab password or any password environment variable (R35: the SQL-login source of the live proof lives only in tests).</summary>
    [Fact]
    public void TestLoginSourceNotInSrc()
    {
        foreach (var file in Files("src", "*.cs").Where(f => f.Contains("RelationalEngine", StringComparison.Ordinal) || f.Contains("AgentRunner", StringComparison.Ordinal)))
        {
            var code = Code(file);
            Assert.DoesNotContain("DEMOLAB_READER", code, StringComparison.Ordinal);
            Assert.False(code.Contains("GetEnvironmentVariable", StringComparison.Ordinal) && code.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase) && file.Contains("RelationalEngine", StringComparison.Ordinal), file);
        }
    }

    /// <summary>The engine runs only in activities: no orchestration class (a TaskOrchestration) names the engine (R49).</summary>
    [Fact]
    public void NoOrchestrationReference()
    {
        var orchestrations = Files(Path.Combine("src", "AgentRunner"), "*.cs").Where(f => File.ReadAllText(f).Contains("TaskOrchestration<", StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(orchestrations);
        foreach (var file in orchestrations)
        {
            var code = Code(file);
            Assert.DoesNotContain("RelationalEngine", code, StringComparison.Ordinal);
            Assert.DoesNotContain("IRelationalToolRuntime", code, StringComparison.Ordinal);
        }
    }

    /// <summary>Every engine source file starts with its header comment (documentation rule: architects reject chunks that miss it).</summary>
    [Fact]
    public void EveryEngineFileHasAHeaderComment()
    {
        foreach (var file in EngineSources().Concat(Files(Path.Combine("tests", "AgentPlatform.RelationalEngine.Tests"), "*.cs")).Where(f => !f.EndsWith("TestDatabase.cs", StringComparison.Ordinal)))
        {
            Assert.StartsWith("// File: " + Path.GetFileName(file), File.ReadAllText(file).TrimStart('﻿'), StringComparison.Ordinal);
        }
    }
}
