// File: PdfLibraryArchitectureTests.cs
// Architecture rules of the document-reading chunk (build-pdf-document-reading), asserted from the repository's own files so a later edit cannot quietly
// break them:
//   * ONLY the adapter project (AgentPlatform.AgentRunner.Pdf.PdfPig) references the PDF library package: no other csproj in src or tests has a PackageReference
//     to PdfPig or UglyToad.*, and no Directory.Build.* or Directory.Packages.* file adds it;
//   * the library's namespace (UglyToad) appears in no source file outside the adapter project (no library type crosses the seam);
//   * the adapter's PackageReference to the library is pinned to one exact version (no range, no wildcard);
//   * the seam lives in the Application project, which still references only Domain and holds no package, and the adapter references nothing but the Application project;
//   * the Infrastructure project reaches the adapter only by project reference, and no host Program.cs mentions the library;
//   * the PDF worker executable (AgentPlatform.AgentRunner.Pdf.Worker) references only the adapter project and no package, is shipped by the Runner host's
//     project reference, and talks only through the raw standard streams (never Console.Write, never a console logger);
//   * no code in the chunk writes to the console.

using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Repository-structure tests for the PDF adapter.</summary>
public sealed class PdfLibraryArchitectureTests
{
    private const string Adapter = "AgentPlatform.AgentRunner.Pdf.PdfPig";
    private const string WorkerProject = "AgentPlatform.AgentRunner.Pdf.Worker";

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !directory.GetFiles("AgentOrchestrationPlatform.sln").Any())
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not find the repository root from " + AppContext.BaseDirectory);
    }

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static IEnumerable<string> Files(string pattern) =>
        new[] { "src", "tests" }
            .Select(folder => Path.Combine(RepositoryRoot(), folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path));

    private static IEnumerable<string> PackageNames(string projectFile) =>
        XDocument.Load(projectFile).Descendants()
            .Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion" or "GlobalPackageReference")
            .Select(e => e.Attribute("Include")?.Value ?? e.Attribute("Update")?.Value ?? string.Empty);

    private static bool IsPdfLibrary(string package) =>
        package.Equals("PdfPig", StringComparison.OrdinalIgnoreCase) || package.StartsWith("UglyToad", StringComparison.OrdinalIgnoreCase);

    /// <summary>Only the adapter project references the PDF library; no other project file, and no shared build file, does.</summary>
    [Fact]
    public void OnlyTheAdapterProject_ReferencesThePdfLibrary()
    {
        var referencing = Files("*.csproj").Where(p => PackageNames(p).Any(IsPdfLibrary)).Select(p => Path.GetFileNameWithoutExtension(p)).ToList();
        Assert.Equal(new[] { Adapter }, referencing);

        foreach (var shared in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" }
            .Select(name => Path.Combine(RepositoryRoot(), name)).Where(File.Exists))
        {
            Assert.DoesNotContain(PackageNames(shared), IsPdfLibrary);
        }
    }

    /// <summary>The library's namespace appears in no source file outside the adapter project.</summary>
    [Fact]
    public void NoSourceOutsideTheAdapter_NamesTheLibrary()
    {
        var offenders = Files("*.cs")
            .Where(p => !p.Contains(Adapter, StringComparison.Ordinal))
            .Where(p => !p.EndsWith("PdfLibraryArchitectureTests.cs", StringComparison.Ordinal))
            .Where(p => Regex.IsMatch(File.ReadAllText(p), @"\bUglyToad\b"))
            .Select(p => Path.GetRelativePath(RepositoryRoot(), p))
            .ToList();

        Assert.Empty(offenders);
    }

    /// <summary>The adapter pins the library to one exact version and references only the Application project.</summary>
    [Fact]
    public void Adapter_PinsAnExactVersion_AndReferencesOnlyTheSeamProject()
    {
        var project = Files("*.csproj").Single(p => Path.GetFileNameWithoutExtension(p) == Adapter);
        var document = XDocument.Load(project);

        var library = Assert.Single(document.Descendants("PackageReference"), e => IsPdfLibrary((string?)e.Attribute("Include") ?? string.Empty));
        var version = (string?)library.Attribute("Version") ?? string.Empty;
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);

        var projectReferences = document.Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension(((string?)e.Attribute("Include") ?? string.Empty).Replace('\\', '/'))).ToList();
        Assert.Equal(new[] { "AgentPlatform.AgentRunner.Application" }, projectReferences);
    }

    /// <summary>The seam project holds no package and references only Domain; Infrastructure reaches the adapter by project reference only; no host names the library.</summary>
    [Fact]
    public void Seam_StaysInTheApplicationProject_AndHostsDoNotNameTheLibrary()
    {
        var application = Files("*.csproj").Single(p => Path.GetFileNameWithoutExtension(p) == "AgentPlatform.AgentRunner.Application");
        var applicationDocument = XDocument.Load(application);
        Assert.Empty(applicationDocument.Descendants("PackageReference"));
        // build-calculate-step: the pure expression engine Domain (references nothing, like AgentContracts.Domain elsewhere) is the one other project Application may reference.
        Assert.Equal(new[] { "AgentPlatform.AgentRunner.Domain", "AgentPlatform.Expressions.Domain" }, applicationDocument.Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension(((string?)e.Attribute("Include") ?? string.Empty).Replace('\\', '/'))).ToArray());
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(application)!, "Documents", "PdfTextExtraction.cs")));

        var infrastructure = Files("*.csproj").Single(p => Path.GetFileNameWithoutExtension(p) == "AgentPlatform.AgentRunner.Infrastructure");
        Assert.Contains(XDocument.Load(infrastructure).Descendants("ProjectReference"), e => ((string?)e.Attribute("Include") ?? string.Empty).Contains(Adapter, StringComparison.Ordinal));

        foreach (var program in Files("Program.cs"))
        {
            Assert.DoesNotContain("UglyToad", File.ReadAllText(program), StringComparison.Ordinal);
            // The worker executable is the one program that names the ADAPTER's namespace (it calls the adapter's worker host); it still never names the library.
            var text = File.ReadAllText(program).Replace(Adapter, string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("PdfPig", text, StringComparison.Ordinal);
        }
    }

    /// <summary>The worker executable is a thin program: it references only the adapter, no package; it uses the raw standard streams; the Runner host references it so it ships beside the Runner; no other executable project references the adapter's parser.</summary>
    [Fact]
    public void Worker_IsAThinExe_ThatShipsBesideTheRunner()
    {
        var project = Files("*.csproj").Single(p => Path.GetFileNameWithoutExtension(p) == WorkerProject);
        var document = XDocument.Load(project);
        Assert.Empty(document.Descendants("PackageReference"));
        Assert.Equal(new[] { Adapter }, document.Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension(((string?)e.Attribute("Include") ?? string.Empty).Replace('\\', '/'))).ToArray());
        Assert.Equal("Exe", document.Descendants("OutputType").Single().Value);

        var program = File.ReadAllText(Path.Combine(Path.GetDirectoryName(project)!, "Program.cs"));
        Assert.Contains("Console.OpenStandardInput", program, StringComparison.Ordinal);
        Assert.Contains("Console.OpenStandardOutput", program, StringComparison.Ordinal);

        var runner = Files("*.csproj").Single(p => Path.GetFileNameWithoutExtension(p) == "AgentPlatform.AgentRunner.Worker");
        Assert.Contains(XDocument.Load(runner).Descendants("ProjectReference"), e => ((string?)e.Attribute("Include") ?? string.Empty).Contains(WorkerProject, StringComparison.Ordinal));

        var referencingAdapter = Files("*.csproj")
            .Where(p => XDocument.Load(p).Descendants("ProjectReference").Any(e => ((string?)e.Attribute("Include") ?? string.Empty).Contains(Adapter, StringComparison.Ordinal)))
            .Select(p => Path.GetFileNameWithoutExtension(p))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(new[] { "AgentPlatform.AgentRunner.Infrastructure", "AgentPlatform.AgentRunner.Pdf.Worker", "AgentPlatform.AgentRunner.Tests" }, referencingAdapter);
    }

    /// <summary>None of the chunk's source files writes to the console or adds the console logger.</summary>
    [Fact]
    public void ChunkSources_NeverWriteToTheConsole()
    {
        var chunkFiles = new[]
        {
            Path.Combine("src", "AgentRunner", Adapter),
            Path.Combine("src", "AgentRunner", "AgentPlatform.AgentRunner.Application", "Documents"),
            Path.Combine("src", "AgentRunner", WorkerProject),
        }.Select(p => Path.Combine(RepositoryRoot(), p)).SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories)).Where(p => !IsBuildOutput(p))
            .Concat(new[] { "ReadDocumentRuntime.cs", "DocumentsAwareConnectorRegistry.cs" }.SelectMany(n => Files(n)))
            .Concat(Files("DocumentReadingServiceCollectionExtensions.cs"))
            .ToList();

        Assert.True(chunkFiles.Count >= 13, "found " + chunkFiles.Count);
        foreach (var file in chunkFiles)
        {
            var code = string.Join('\n', File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            Assert.DoesNotContain("Console.Write", code, StringComparison.Ordinal);
            Assert.DoesNotContain("AddConsole", code, StringComparison.Ordinal);
        }
    }
}
