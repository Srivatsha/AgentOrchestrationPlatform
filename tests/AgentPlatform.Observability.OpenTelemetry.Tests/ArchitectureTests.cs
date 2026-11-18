// File: ArchitectureTests.cs
// Enforces the vendor-neutral rule (owner decision, 2026-11-14) by reading the repository itself: no project except the adapter
// AgentPlatform.Observability.OpenTelemetry, the three hosts and the test projects references an OpenTelemetry.* package, no source
// file outside the adapter and the hosts' Program.cs imports an OpenTelemetry namespace, and each host registers the adapter exactly
// once through AddPlatformTelemetry. A failure here names the offending project or file.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace AgentPlatform.Observability.OpenTelemetry.Tests;

/// <summary>Repository-level architecture rules for telemetry.</summary>
public sealed class ArchitectureTests
{
    private static readonly string[] Hosts =
    {
        "AgentPlatform.PlatformApi", "AgentPlatform.AgentRunner.Worker", "AgentPlatform.CredentialBroker.Api",
    };

    private const string Adapter = "AgentPlatform.Observability.OpenTelemetry";

    /// <summary>Returns the component folder under src that holds a project, which is the second dotted segment of its name.</summary>
    /// <param name="project">The project name, for example AgentPlatform.PlatformApi.</param>
    /// <returns>The component folder name, for example PlatformApi.</returns>
    private static string ComponentOf(string project) => project.Split('.')[1];

    /// <summary>
    /// Finds the repository root by walking up from the test output to the folder holding the solution file.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Start at the test base directory.
    /// 2. Walk to the parent until a folder contains the solution.
    /// 3. Return it, or throw when none is found.
    /// </remarks>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !directory.GetFiles("AgentOrchestrationPlatform.sln").Any())
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not find the repository root from " + AppContext.BaseDirectory);
    }

    /// <summary>Lists the project files under a repository folder, excluding build output.</summary>
    private static IEnumerable<string> ProjectFiles(string folder) =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), folder), "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>Lists the OpenTelemetry package names a project file references or versions.</summary>
    private static IEnumerable<string> OpenTelemetryPackages(string csproj) =>
        XDocument.Load(csproj).Descendants()
            .Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion")
            .Select(e => e.Attribute("Include")?.Value ?? e.Attribute("Update")?.Value ?? string.Empty)
            .Where(name => name.StartsWith("OpenTelemetry", StringComparison.OrdinalIgnoreCase));

    /// <summary>Only the adapter, the three hosts and test projects may reference an OpenTelemetry package.</summary>
    [Fact]
    public void OnlyAdapterHostsAndTests_ReferenceOpenTelemetryPackages()
    {
        var offenders = new List<string>();
        foreach (var project in ProjectFiles("src"))
        {
            var name = Path.GetFileNameWithoutExtension(project);
            if (name == Adapter || Hosts.Contains(name))
            {
                continue;
            }

            offenders.AddRange(OpenTelemetryPackages(project).Select(p => $"{name} references {p}"));
        }

        Assert.True(offenders.Count == 0, "Projects outside the adapter and the three hosts must not reference OpenTelemetry packages: " + string.Join("; ", offenders));
    }

    /// <summary>Lists every MSBuild props and targets file that applies to the source and test trees (the repository root's Directory.* files and any under src or tests).</summary>
    /// <returns>The file paths, excluding build output folders.</returns>
    private static IEnumerable<string> BuildImportFiles()
    {
        var root = RepositoryRoot();
        var found = new List<string>();
        found.AddRange(Directory.EnumerateFiles(root, "Directory.*.props", SearchOption.TopDirectoryOnly));
        found.AddRange(Directory.EnumerateFiles(root, "Directory.*.targets", SearchOption.TopDirectoryOnly));
        found.AddRange(Directory.EnumerateFiles(root, "Directory.Packages.props", SearchOption.TopDirectoryOnly));
        foreach (var folder in new[] { "src", "tests" })
        {
            foreach (var pattern in new[] { "*.props", "*.targets" })
            {
                found.AddRange(Directory.EnumerateFiles(Path.Combine(root, folder), pattern, SearchOption.AllDirectories));
            }
        }

        return found
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A shared props or targets file would add an OpenTelemetry package (or a global using) to every project it covers, which the per-project check
    /// cannot see. No such file may carry a package reference or a Using item for OpenTelemetry; a central PackageVersion pin alone is allowed
    /// because a version pin adds no reference.
    /// </summary>
    [Fact]
    public void SharedBuildFiles_DoNotAddOpenTelemetryReferencesToEveryProject()
    {
        var offenders = new List<string>();
        foreach (var file in BuildImportFiles())
        {
            var references = XDocument.Load(file).Descendants()
                .Where(e => e.Name.LocalName is "PackageReference" or "GlobalPackageReference" or "Using")
                .Select(e => e.Attribute("Include")?.Value ?? e.Attribute("Update")?.Value ?? string.Empty)
                .Where(name => name.StartsWith("OpenTelemetry", StringComparison.OrdinalIgnoreCase));
            offenders.AddRange(references.Select(r => $"{Path.GetRelativePath(RepositoryRoot(), file)} adds {r}"));
        }

        Assert.True(offenders.Count == 0, "Shared MSBuild files must not add OpenTelemetry references or usings: " + string.Join("; ", offenders));
    }

    /// <summary>Only the three hosts (in src) and test projects (under tests) may take a project reference on the adapter; no component, library or other adapter may.</summary>
    [Fact]
    public void OnlyTheThreeHostsAndTestProjects_ReferenceTheAdapterProject()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();
        foreach (var folder in new[] { "src", "tests" })
        {
            foreach (var project in ProjectFiles(folder))
            {
                var name = Path.GetFileNameWithoutExtension(project);
                var referencesAdapter = XDocument.Load(project).Descendants()
                    .Where(e => e.Name.LocalName == "ProjectReference")
                    .Select(e => Path.GetFileNameWithoutExtension((e.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/')))
                    .Contains(Adapter);
                var allowed = folder == "tests" || Hosts.Contains(name);
                if (referencesAdapter && !allowed)
                {
                    offenders.Add(Path.GetRelativePath(root, project));
                }
            }
        }

        // Shared files can add a ProjectReference to every project they cover too.
        foreach (var file in BuildImportFiles())
        {
            if (XDocument.Load(file).Descendants().Any(e => e.Name.LocalName == "ProjectReference" && (e.Attribute("Include")?.Value ?? string.Empty).Contains(Adapter, StringComparison.Ordinal)))
            {
                offenders.Add(Path.GetRelativePath(root, file));
            }
        }

        Assert.True(offenders.Count == 0, "Only the three hosts and test projects may reference the adapter project: " + string.Join("; ", offenders));
    }

    /// <summary>The adapter really does carry the OpenTelemetry packages, pinned to exact versions (no floating ranges).</summary>
    [Fact]
    public void Adapter_PinsExactOpenTelemetryVersions()
    {
        var project = ProjectFiles("src").Single(p => Path.GetFileNameWithoutExtension(p) == Adapter);
        var references = XDocument.Load(project).Descendants("PackageReference")
            .Where(e => ((string?)e.Attribute("Include") ?? string.Empty).StartsWith("OpenTelemetry", StringComparison.Ordinal))
            .ToList();
        Assert.True(references.Count >= 5, "The adapter should reference the SDK, hosting, OTLP and instrumentation packages.");
        foreach (var reference in references)
        {
            var version = (string?)reference.Attribute("Version") ?? string.Empty;
            Assert.Matches(@"^\d+\.\d+\.\d+(-[A-Za-z0-9.]+)?$", version);
        }
    }

    // Comments, string and character literals, which may legitimately MENTION OpenTelemetry names (for example the constants class), are blanked
    // out before scanning. The alternation is tried left to right at each position, so a "//" inside a string is part of the string.
    private static readonly Regex NonCode = new(
        @"//[^\n]*|/\*.*?\*/|@""(?:[^""]|"""")*""|\$?""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])'",
        RegexOptions.Singleline | RegexOptions.Compiled);

    // A using directive of any shape (plain, global, static, alias) naming an OpenTelemetry namespace, or any fully qualified use of one of the
    // SDK namespaces. The look-behind keeps AgentPlatform.Observability.OpenTelemetry.* (the adapter's own namespace) from matching.
    private static readonly Regex OpenTelemetryUse = new(
        @"^\s*(?:global\s+)?using\s+(?:static\s+)?(?:\w+\s*=\s*)?(?:global::)?OpenTelemetry\b"
        + @"|(?<![\w.])(?:global::)?OpenTelemetry\.(?:Trace|Metrics|Logs|Resources|Exporter|Instrumentation|Context)\b",
        RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>The detector recognises every import shape and ignores comments and strings (so the repository check below can be trusted).</summary>
    [Theory]
    [InlineData("using OpenTelemetry;", true)]
    [InlineData("global using OpenTelemetry.Trace;", true)]
    [InlineData("using static OpenTelemetry.Sdk;", true)]
    [InlineData("using Otel = OpenTelemetry.Trace.TracerProvider;", true)]
    [InlineData("var p = OpenTelemetry.Metrics.MeterProvider.Create();", true)]
    [InlineData("var p = global::OpenTelemetry.Trace.Sdk.CreateTracerProviderBuilder();", true)]
    [InlineData("using AgentPlatform.Observability.OpenTelemetry;", false)]
    [InlineData("var x = AgentPlatform.Observability.OpenTelemetry.Foo.Bar;", false)]
    [InlineData("// using OpenTelemetry.Trace;", false)]
    [InlineData("/* OpenTelemetry.Trace.Foo */ var a = 1;", false)]
    [InlineData("const string Name = \"OpenTelemetry.Trace.Foo\";", false)]
    [InlineData("const string Name = @\"using OpenTelemetry;\";", false)]
    public void ImportDetector_RecognisesEveryShape_AndIgnoresCommentsAndStrings(string source, bool expected) =>
        Assert.Equal(expected, OpenTelemetryUse.IsMatch(NonCode.Replace(source, " ")));

    /// <summary>No source file outside the adapter project imports or names an OpenTelemetry type, in any using form or fully qualified.</summary>
    [Fact]
    public void NoComponentSourceImportsOpenTelemetryNamespaces()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            if (file.Contains(Adapter + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            if (OpenTelemetryUse.IsMatch(NonCode.Replace(File.ReadAllText(file), " ")))
            {
                offenders.Add(Path.GetRelativePath(RepositoryRoot(), file));
            }
        }

        Assert.True(offenders.Count == 0, "These files import an OpenTelemetry namespace: " + string.Join("; ", offenders));
    }

    /// <summary>Each host calls the single registration extension exactly once and nothing else about the SDK.</summary>
    [Fact]
    public void EachHost_RegistersTelemetryThroughTheOneAdapterCall()
    {
        foreach (var host in Hosts)
        {
            var program = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", ComponentOf(host), host, "Program.cs"));
            Assert.Equal(1, Regex.Matches(program, @"AddPlatformTelemetry\(builder\.Configuration\)").Count);
            Assert.DoesNotContain("AddOpenTelemetry", program);
            Assert.DoesNotContain("TracerProvider", program);
            Assert.Contains($"ProjectReference Include=\"..\\..\\{ComponentOf(Adapter)}\\{Adapter}\\{Adapter}.csproj\"", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", ComponentOf(host), host, host + ".csproj")));
        }
    }

    /// <summary>Each host's nlog.config renders the ambient trace and span ids, with the extension that provides the renderer referenced by its project.</summary>
    [Fact]
    public void EachHost_LogLinesCarryTraceAndSpanIds()
    {
        foreach (var host in Hosts)
        {
            var config = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", ComponentOf(host), host, "nlog.config"));
            Assert.Contains("${activity:property=TraceId}", config);
            Assert.Contains("${activity:property=SpanId}", config);
            Assert.Contains("<add assembly=\"NLog.DiagnosticSource\" />", config);
            Assert.Contains("NLog.DiagnosticSource", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", ComponentOf(host), host, host + ".csproj")));
            var code = string.Join(Environment.NewLine, File.ReadAllLines(Path.Combine(RepositoryRoot(), "src", ComponentOf(host), host, "Program.cs")).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            Assert.DoesNotContain("Console.WriteLine", code);
            Assert.DoesNotContain("AddConsole()", code);
        }
    }

    /// <summary>Lists source files under src that are not in an Observability project, excluding build output.</summary>
    private static IEnumerable<string> SourceFilesOutsideObservability() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => !Path.GetRelativePath(Path.Combine(RepositoryRoot(), "src"), f).StartsWith("Observability" + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    /// <summary>Returns a file's lines without comment-only lines, so a rule scans code and not prose.</summary>
    private static string CodeOnly(string file) =>
        string.Join('\n', File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    /// <summary>
    /// T2: no code outside the Observability projects reads Activity baggage, the trace-state string, or a parent span, so no tenant, user,
    /// project or permission decision can be made from ambient trace data a caller could have supplied.
    /// </summary>
    [Fact]
    public void NoCodeOutsideObservability_ReadsBaggageTraceStateOrParentSpans()
    {
        var forbidden = new Regex(
            @"\bBaggage\b|GetBaggageItem|AddBaggage|SetBaggage|\.Baggage\b|TraceStateString|Activity\.Current\??\.Parent\b|\.ParentSpanId\b|\.ParentId\b|Activity\.Current\??\.GetTagItem|\.HasRemoteParent\b");
        var offenders = new List<string>();
        foreach (var file in SourceFilesOutsideObservability())
        {
            // The only legitimate reader of these APIs outside the Observability projects would be a bug; hosts' Program.cs files included.
            if (forbidden.IsMatch(CodeOnly(file)))
            {
                offenders.Add(Path.GetRelativePath(RepositoryRoot(), file));
            }
        }

        Assert.True(offenders.Count == 0, "These files read baggage, TraceStateString or a parent span: " + string.Join("; ", offenders));
    }

    /// <summary>
    /// T9: CaptureContent is host configuration only. Nothing outside the Observability projects mentions it, the Console never sets it, and no
    /// committed appsettings file turns it on.
    /// </summary>
    [Fact]
    public void CaptureContent_IsHostConfigurationOnly()
    {
        var offenders = SourceFilesOutsideObservability().Where(f => File.ReadAllText(f).Contains("CaptureContent", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(RepositoryRoot(), f)).ToList();
        Assert.True(offenders.Count == 0, "CaptureContent must not be referenced outside the Observability projects: " + string.Join("; ", offenders));

        var consoleSource = Path.Combine(RepositoryRoot(), "frontend", "console", "src");
        if (Directory.Exists(consoleSource))
        {
            var ui = Directory.EnumerateFiles(consoleSource, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".tsx", StringComparison.Ordinal))
                .Where(f => File.ReadAllText(f).Contains("CaptureContent", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetRelativePath(RepositoryRoot(), f)).ToList();
            Assert.True(ui.Count == 0, "The Console must not offer CaptureContent: " + string.Join("; ", ui));
        }

        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "appsettings*.json", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            Assert.DoesNotMatch(@"""CaptureContent""\s*:\s*true", File.ReadAllText(file));
        }
    }

    /// <summary>T8: the adapter never records exception events (RecordException stays off) and always installs the sanitizing processor.</summary>
    [Fact]
    public void Adapter_DoesNotRecordExceptions_AndInstallsTheSanitizer()
    {
        var code = CodeOnly(Path.Combine(RepositoryRoot(), "src", ComponentOf(Adapter), Adapter, "PlatformTelemetryServiceCollectionExtensions.cs"));
        Assert.DoesNotContain("RecordException = true", code);
        Assert.Equal(3, Regex.Matches(code, @"RecordException = false").Count);
        Assert.Contains("SanitizingProcessor", code);
    }

    /// <summary>No component source writes a span or metric attribute name as a string literal that the constants class already defines.</summary>
    [Fact]
    public void GenAiAttributeNames_AreDefinedOnlyInTheConstantsClass()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.EndsWith("TelemetryAttributeNames.cs", StringComparison.Ordinal))
            {
                continue;
            }

            if (File.ReadAllText(file).Contains("\"gen_ai.", StringComparison.Ordinal))
            {
                offenders.Add(Path.GetRelativePath(RepositoryRoot(), file));
            }
        }

        Assert.True(offenders.Count == 0, "gen_ai.* literals outside TelemetryAttributeNames: " + string.Join("; ", offenders));
    }
}
