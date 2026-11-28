// File: TabularArchitectureTests.cs
// Purpose: SE-T22 (TF-C08, TF-C10, TF-C21, TF-C25): the TabularFiles assemblies have no PackageReference, follow the dependency rule (Domain references nothing
// of ours, Application only Domain) and never reference XmlDocument, XDocument, XPathDocument, XslCompiledTransform, DataSet, Encoding.RegisterProvider,
// File, Directory, FileStream, Regex, Console, a logger, IArtifactWriter or IResultArtifactSink. The checks read the compiled metadata (type and member
// references), so comments in source files cannot cause false positives or hide a use.
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using AgentPlatform.TabularFiles.Application;
using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.TabularFiles.Tests;

public class TabularArchitectureTests
{
    private static readonly Assembly[] Assemblies = { typeof(TableReadOptions).Assembly, typeof(TabularFileReader).Assembly };

    private static readonly string[] ForbiddenTypes =
    {
        "XmlDocument", "XmlDataDocument", "XDocument", "XPathDocument", "XslCompiledTransform", "XslTransform", "DataSet", "DataTable",
        "File", "Directory", "FileStream", "FileInfo", "DirectoryInfo", "StreamWriter", "StreamReader", "Regex", "RegexOptions", "Console",
        "ILogger", "ILogger`1", "IArtifactWriter", "IResultArtifactSink", "HttpClient", "Process", "Activator", "Assembly"
    };

    /// <summary>Names of every type referenced by an assembly's metadata.</summary>
    private static IReadOnlyList<(string Namespace, string Name)> TypeRefs(Assembly a)
    {
        using var stream = File.OpenRead(a.Location);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        return md.TypeReferences.Select(h => md.GetTypeReference(h)).Select(t => (md.GetString(t.Namespace), md.GetString(t.Name))).ToList();
    }

    private static IReadOnlyList<string> MemberRefs(Assembly a)
    {
        using var stream = File.OpenRead(a.Location);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        return md.MemberReferences.Select(h => md.GetString(md.GetMemberReference(h).Name)).ToList();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "TabularFiles"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void NoPackages_NoProjectReferencesBeyondTheDependencyRule()
    {
        string root = RepoRoot();
        var domain = System.Xml.Linq.XDocument.Load(Path.Combine(root, "src", "TabularFiles", "AgentPlatform.TabularFiles.Domain", "AgentPlatform.TabularFiles.Domain.csproj"));
        var app = System.Xml.Linq.XDocument.Load(Path.Combine(root, "src", "TabularFiles", "AgentPlatform.TabularFiles.Application", "AgentPlatform.TabularFiles.Application.csproj"));
        Assert.Empty(domain.Descendants("PackageReference"));
        Assert.Empty(domain.Descendants("ProjectReference"));
        Assert.Empty(app.Descendants("PackageReference"));
        var projectRefs = app.Descendants("ProjectReference").Select(e => (string?)e.Attribute("Include")).ToList();
        Assert.Single(projectRefs);
        Assert.Contains("AgentPlatform.TabularFiles.Domain.csproj", projectRefs[0]);
    }

    [Fact]
    public void DependencyRule_ByAssemblyReferences()
    {
        var domainRefs = typeof(TableReadOptions).Assembly.GetReferencedAssemblies().Select(n => n.Name!).ToList();
        Assert.DoesNotContain(domainRefs, n => n.StartsWith("AgentPlatform."));
        var appRefs = typeof(TabularFileReader).Assembly.GetReferencedAssemblies().Select(n => n.Name!).Where(n => n.StartsWith("AgentPlatform.")).ToList();
        Assert.Equal(new[] { "AgentPlatform.TabularFiles.Domain" }, appRefs);
        foreach (var a in Assemblies)
            Assert.All(a.GetReferencedAssemblies().Select(n => n.Name!).Where(n => !n.StartsWith("AgentPlatform.")),
                n => Assert.True(n.StartsWith("System") || n == "netstandard" || n == "mscorlib", "unexpected reference " + n));
    }

    [Fact]
    public void NoDomXmlApis_NoFileSystemOrWriter_NoBacktrackingRegex_NoLogging()
    {
        foreach (var a in Assemblies)
        {
            var refs = TypeRefs(a);
            var hits = refs.Where(r => ForbiddenTypes.Contains(r.Name)).Select(r => r.Namespace + "." + r.Name).ToList();
            Assert.True(hits.Count == 0, a.GetName().Name + " references " + string.Join(", ", hits));
        }
    }

    [Fact]
    public void NoRegisterProvider_InAnyTabularAssembly()
    {
        foreach (var a in Assemblies) Assert.DoesNotContain("RegisterProvider", MemberRefs(a));
    }

    [Fact]
    public void XmlReaderIsTheOnlyXmlParser()
    {
        var xml = TypeRefs(typeof(TableReadOptions).Assembly).Where(r => r.Namespace.StartsWith("System.Xml")).Select(r => r.Name).Distinct().ToList();
        Assert.Contains("XmlReader", xml);
        Assert.All(xml, n => Assert.Contains(n, new[] { "XmlReader", "XmlReaderSettings", "XmlException", "XmlNodeType", "DtdProcessing", "XmlResolver" }));
    }

    [Fact]
    public void EveryTypeIsInTheTabularNamespace()
    {
        foreach (var a in Assemblies)
            Assert.All(a.GetTypes().Where(t => !t.Name.StartsWith("<") && (t.Namespace ?? "").StartsWith("AgentPlatform")),
                t => Assert.StartsWith("AgentPlatform.TabularFiles.", t.Namespace));
    }
}
