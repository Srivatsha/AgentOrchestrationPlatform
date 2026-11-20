// File: BrowserArchitectureTests.cs
// Architecture rules of the Browser engine, checked by reading the repository's own project files and sources (threat model BE-C40, BE-C45, BE-C46, BE-C53, BE-C54, BE-C55):
//   * only the Playwright adapter project references Microsoft.Playwright (package and source), at an EXACT version;
//   * the Platform API and the Gateway reach no BrowserEngine project, directly or through other project references; only the Runner composes the engine;
//   * the layers hold: Domain references nothing, Application only Domain, Infrastructure not the Playwright package;
//   * the engine never installs or downloads browsers, never ignores default arguments, never selects a channel or an executable;
//   * no orchestration type references the engine (browser code runs in activities only);
//   * the browsers folder is git-ignored.
// Comment lines are ignored by the source scans so a header may describe what the code does NOT do.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>Reads projects and sources to prove the architecture rules.</summary>
public sealed class BrowserArchitectureTests
{
    private static readonly string Root = FindRoot();

    /// <summary>Finds the repository root from the test build folder.</summary>
    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AgentOrchestrationPlatform.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    /// <summary>Lists the project files under a folder.</summary>
    private static IEnumerable<string> Projects(string folder) =>
        Directory.EnumerateFiles(Path.Combine(Root, folder), "*.csproj", SearchOption.AllDirectories).Where(p => !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));

    /// <summary>Lists the project references of a project file.</summary>
    private static IEnumerable<string> References(string project) =>
        XDocument.Load(project).Descendants("ProjectReference").Select(e => (string)e.Attribute("Include")!).Select(r => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, r.Replace('\\', Path.DirectorySeparatorChar))));

    /// <summary>Lists the package references of a project file.</summary>
    private static IEnumerable<string> Packages(string project) => XDocument.Load(project).Descendants("PackageReference").Select(e => (string)e.Attribute("Include")!);

    /// <summary>Computes every project a project references, directly or not.</summary>
    private static HashSet<string> Closure(string project)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(project));
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!seen.Add(current) || !File.Exists(current))
            {
                continue;
            }

            foreach (var reference in References(current))
            {
                stack.Push(reference);
            }
        }

        return seen;
    }

    /// <summary>Reads the lines of a source file that are not comment lines.</summary>
    private static IEnumerable<string> CodeLines(string file) =>
        File.ReadLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal));

    /// <summary>Lists the source files under a folder, without build output.</summary>
    private static IEnumerable<string> Sources(string folder) =>
        Directory.EnumerateFiles(Path.Combine(Root, folder), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));

    /// <summary>BE-C53: only the Playwright adapter project references the package or uses its namespace.</summary>
    [Fact]
    public void OnlyEngineReferencesPlaywright()
    {
        var adapter = Path.Combine(Root, "src", "BrowserEngine", "AgentPlatform.BrowserEngine.Playwright");
        foreach (var project in Projects("src"))
        {
            var references = Packages(project).Any(p => p.Contains("Playwright", StringComparison.OrdinalIgnoreCase));
            Assert.True((Path.GetDirectoryName(project) == adapter) == references, project);
        }

        foreach (var file in Sources("src").Where(f => !f.StartsWith(adapter, StringComparison.OrdinalIgnoreCase)))
        {
            Assert.DoesNotContain(CodeLines(file), l => l.Contains("using Microsoft.Playwright", StringComparison.Ordinal) || l.Contains("Microsoft.Playwright.", StringComparison.Ordinal));
        }
    }

    /// <summary>BE-C53, BE-C55: the Platform API and the Gateway (and their transitive references) hold no BrowserEngine project; only the Runner composes the engine.</summary>
    [Fact]
    public void PlatformApiDoesNotReferenceBrowserEngine()
    {
        foreach (var project in Projects(Path.Combine("src", "PlatformApi")).Concat(Projects(Path.Combine("src", "WebApiGateway"))))
        {
            Assert.DoesNotContain(Closure(project), p => p.Contains("BrowserEngine", StringComparison.OrdinalIgnoreCase));
        }

        var composers = Projects("src")
            .Where(p => !p.Contains(Path.Combine("src", "BrowserEngine")) && References(p).Any(r => r.Contains("BrowserEngine", StringComparison.OrdinalIgnoreCase)))
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .ToList();
        Assert.Equal(new[] { "AgentPlatform.AgentRunner.Infrastructure" }, composers);
    }

    /// <summary>The layers hold: Domain references nothing, Application only Domain projects (its own, and the ONE shared pure rules project CredentialHosts.Domain with the fixed
    /// destination protections, build-destination-simplification, which itself references nothing), and Infrastructure does not name the package.</summary>
    [Fact]
    public void LayersHold()
    {
        var folder = Path.Combine(Root, "src", "BrowserEngine");
        var domain = Path.Combine(folder, "AgentPlatform.BrowserEngine.Domain", "AgentPlatform.BrowserEngine.Domain.csproj");
        var application = Path.Combine(folder, "AgentPlatform.BrowserEngine.Application", "AgentPlatform.BrowserEngine.Application.csproj");
        var infrastructure = Path.Combine(folder, "AgentPlatform.BrowserEngine.Infrastructure", "AgentPlatform.BrowserEngine.Infrastructure.csproj");
        var sharedRules = Path.Combine(Root, "src", "CredentialHosts", "AgentPlatform.CredentialHosts.Domain", "AgentPlatform.CredentialHosts.Domain.csproj");
        Assert.Empty(References(domain));
        Assert.Empty(Packages(domain));
        Assert.Empty(References(sharedRules));
        Assert.Empty(Packages(sharedRules));
        Assert.Equal(
            new[] { Path.GetFullPath(Path.GetDirectoryName(domain)!), Path.GetFullPath(Path.GetDirectoryName(sharedRules)!) }.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(),
            References(application).Select(r => Path.GetDirectoryName(r)!).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.DoesNotContain(Packages(infrastructure), p => p.Contains("Playwright", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Packages(application), p => p.Contains("Playwright", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>BE-C45: the package is referenced with an exact version range, [x.y.z].</summary>
    [Fact]
    public void PlaywrightVersionIsExact()
    {
        var project = Path.Combine(Root, "src", "BrowserEngine", "AgentPlatform.BrowserEngine.Playwright", "AgentPlatform.BrowserEngine.Playwright.csproj");
        var version = XDocument.Load(project).Descendants("PackageReference").Single(e => (string)e.Attribute("Include")! == "Microsoft.Playwright").Attribute("Version")!.Value;
        Assert.Matches(@"^\[\d+\.\d+\.\d+\]$", version);
    }

    /// <summary>BE-C46: the engine never installs or downloads browsers: no Program.Main, no install call.</summary>
    [Fact]
    public void NoRuntimeInstall()
    {
        foreach (var file in Sources(Path.Combine("src", "BrowserEngine")))
        {
            var code = string.Join('\n', CodeLines(file));
            Assert.DoesNotContain("Playwright.Program", code);
            Assert.DoesNotContain("Program.Main", code);
            Assert.DoesNotMatch(@"\.Install(Async)?\(", code);
            Assert.DoesNotContain("install chromium", code, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>BE-C40, BE-C45: no ignored default arguments, no channel, no executable path, no sandbox switch off.</summary>
    [Fact]
    public void NoIgnoreDefaultArgs()
    {
        foreach (var file in Sources(Path.Combine("src", "BrowserEngine")))
        {
            var code = string.Join('\n', CodeLines(file));
            foreach (var forbidden in new[] { "IgnoreDefaultArgs", "IgnoreAllDefaultArgs", "Channel =", "ExecutablePath", "ChromiumSandbox = false", "--no-sandbox", "ConnectOverCDP", "remote-debugging" })
            {
                Assert.DoesNotContain(forbidden, code);
            }
        }
    }

    /// <summary>BE-C54: no orchestration type names the engine; the only Runner code that reaches the engine is the tool dispatch and the run-end activity (through Application interfaces).</summary>
    [Fact]
    public void NoOrchestrationReference()
    {
        var orchestration = Path.Combine("src", "AgentRunner", "AgentPlatform.AgentRunner.Infrastructure", "Orchestration");
        foreach (var file in Sources(orchestration).Where(f => Path.GetFileName(f).StartsWith("WorkflowOrchestration", StringComparison.Ordinal)))
        {
            var code = string.Join('\n', CodeLines(file));
            Assert.DoesNotContain("BrowserEngine", code);
            Assert.DoesNotContain("Playwright", code);
        }

        var runEnd = string.Join('\n', CodeLines(Path.Combine(Root, orchestration, "RecordRunEndActivity.cs")));
        Assert.DoesNotContain("Playwright", runEnd);
        Assert.DoesNotContain("Infrastructure", runEnd.Replace("AgentRunner.Infrastructure", string.Empty));
    }

    /// <summary>BE-C46: the browsers folder is git-ignored so browser binaries are never committed.</summary>
    [Fact]
    public void BrowsersFolderIsGitIgnored() => Assert.Contains(".browsers/", File.ReadAllLines(Path.Combine(Root, ".gitignore")).Select(l => l.Trim()));

    /// <summary>BE-C26: the engine does not subscribe to page-side logging events or write console output; logging is ILogger only.</summary>
    [Fact]
    public void NoPageSideLoggingAndNoConsoleOutput()
    {
        foreach (var file in Sources(Path.Combine("src", "BrowserEngine")))
        {
            var code = string.Join('\n', CodeLines(file));
            foreach (var forbidden in new[] { ".Console +=", ".PageError +=", ".Request +=", ".Response +=", ".RequestFailed +=", "Console.Write", "AddConsole" })
            {
                Assert.DoesNotContain(forbidden, code);
            }
        }
    }

    /// <summary>The Runner's engine composition is one line in the Runner's composition file, and no OpenTelemetry package is referenced by the engine projects (telemetry stays in its own project).</summary>
    [Fact]
    public void EngineProjectsReferenceNoTelemetryPackage()
    {
        foreach (var project in Projects(Path.Combine("src", "BrowserEngine")))
        {
            Assert.DoesNotContain(Packages(project), p => p.StartsWith("OpenTelemetry", StringComparison.OrdinalIgnoreCase));
        }

        Assert.Single(Regex.Matches(File.ReadAllText(Path.Combine(Root, "src", "AgentRunner", "AgentPlatform.AgentRunner.Infrastructure", "DependencyInjection", "AgentRunnerInfrastructureServiceCollectionExtensions.cs")), "AddBrowserEngine"));
    }
}
