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

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !directory.GetFiles("AgentOrchestrationPlatform.sln").Any())
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not find the repository root from " + AppContext.BaseDirectory);
    }

    private static IEnumerable<string> ProjectFiles(string folder) =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), folder), "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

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

    /// <summary>No source file outside the adapter project, the hosts' Program.cs and generated files imports an OpenTelemetry namespace.</summary>
    [Fact]
    public void NoComponentSourceImportsOpenTelemetryNamespaces()
    {
        var offenders = new List<string>();
        var import = new Regex(@"^\s*using\s+(static\s+)?(\w+\s*=\s*)?OpenTelemetry\b", RegexOptions.Multiline);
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

            if (import.IsMatch(File.ReadAllText(file)))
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
            var program = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", host, "Program.cs"));
            Assert.Equal(1, Regex.Matches(program, @"AddPlatformTelemetry\(builder\.Configuration\)").Count);
            Assert.DoesNotContain("AddOpenTelemetry", program);
            Assert.DoesNotContain("TracerProvider", program);
            Assert.Contains($"ProjectReference Include=\"..\\{Adapter}\\{Adapter}.csproj\"", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", host, host + ".csproj")));
        }
    }

    /// <summary>Each host's nlog.config renders the ambient trace and span ids, with the extension that provides the renderer referenced by its project.</summary>
    [Fact]
    public void EachHost_LogLinesCarryTraceAndSpanIds()
    {
        foreach (var host in Hosts)
        {
            var config = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", host, "nlog.config"));
            Assert.Contains("${activity:property=TraceId}", config);
            Assert.Contains("${activity:property=SpanId}", config);
            Assert.Contains("<add assembly=\"NLog.DiagnosticSource\" />", config);
            Assert.Contains("NLog.DiagnosticSource", File.ReadAllText(Path.Combine(RepositoryRoot(), "src", host, host + ".csproj")));
            var code = string.Join(Environment.NewLine, File.ReadAllLines(Path.Combine(RepositoryRoot(), "src", host, "Program.cs")).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            Assert.DoesNotContain("Console.WriteLine", code);
            Assert.DoesNotContain("AddConsole()", code);
        }
    }

    private static IEnumerable<string> SourceFilesOutsideObservability() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => !Path.GetRelativePath(Path.Combine(RepositoryRoot(), "src"), f).StartsWith("AgentPlatform.Observability.", StringComparison.Ordinal));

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
        var code = CodeOnly(Path.Combine(RepositoryRoot(), "src", Adapter, "PlatformTelemetryServiceCollectionExtensions.cs"));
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
