// File: ArchitectureTests.cs
// Architecture tests of email intake: MailKit/MimeKit only in the adapter with an exact version (EI-C46), no protocol logger and no HTTP client in the adapter
// (EI-C11, EI-C16), the Clean Architecture reference rules of the new component, and no Console output anywhere in it (EI-C44).

using System.Reflection;
using System.Text.RegularExpressions;
using AgentPlatform.EmailIntake.MailKit;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>EI-C11, EI-C16, EI-C46.</summary>
public sealed class MailKitArchitectureTests
{
    /// <summary>The repository root (the folder holding the solution file).</summary>
    internal static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentOrchestrationPlatform.sln")))
            {
                dir = dir.Parent;
            }

            return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }

    /// <summary>EI-C46: every csproj under src and tests; only the adapter names MailKit or MimeKit, with an exact [x.y.z] version.</summary>
    [Fact]
    public void OnlyAdapterReferencesMailKit()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(RepoRoot, "tests"), "*.csproj", SearchOption.AllDirectories)))
        {
            var text = File.ReadAllText(file);
            var references = Regex.Matches(text, "PackageReference\\s+Include=\"(MailKit|MimeKit)[^\"]*\"\\s+Version=\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (references.Count == 0)
            {
                continue;
            }

            if (!file.EndsWith("AgentPlatform.EmailIntake.MailKit.csproj", StringComparison.OrdinalIgnoreCase))
            {
                offenders.Add(Path.GetFileName(file));
            }

            foreach (Match m in references)
            {
                Assert.Matches("^\\[\\d+\\.\\d+\\.\\d+\\]$", m.Groups[2].Value);
            }
        }

        Assert.Empty(offenders);
        var loadedOutsideAdapter = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name is { } n && n.StartsWith("AgentPlatform.", StringComparison.Ordinal) && n != "AgentPlatform.EmailIntake.MailKit" && n != "AgentPlatform.EmailIntake.Tests")
            .Where(a => a.GetReferencedAssemblies().Any(r => r.Name is "MailKit" or "MimeKit"))
            .Select(a => a.GetName().Name)
            .ToList();
        Assert.Empty(loadedOutsideAdapter);
    }

    /// <summary>EI-C11: no type of the adapter references MailKit's ProtocolLogger (no field, property, constructor or method signature uses it).</summary>
    [Fact]
    public void ProtocolLoggerNeverReferenced()
    {
        var assembly = typeof(ImapMailboxClientFactory).Assembly;
        foreach (var type in assembly.GetTypes())
        {
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                var types = member switch
                {
                    FieldInfo f => new[] { f.FieldType },
                    PropertyInfo p => new[] { p.PropertyType },
                    MethodBase m => m.GetParameters().Select(x => x.ParameterType).ToArray(),
                    _ => Array.Empty<Type>(),
                };
                Assert.DoesNotContain(types, t => t.FullName?.Contains("ProtocolLogger", StringComparison.Ordinal) == true);
            }
        }

        var source = string.Join("\n", Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "EmailIntake"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));
        Assert.DoesNotContain("new ProtocolLogger", source, StringComparison.Ordinal);
    }

    /// <summary>EI-C16: the adapter holds no HTTP client (nothing in it can fetch a URL from a message).</summary>
    [Fact]
    public void NoHttpClientInAdapter()
    {
        var assembly = typeof(ImapMailboxClientFactory).Assembly;
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), r => r.Name == "System.Net.Http");
        var source = string.Join("\n", Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "EmailIntake", "AgentPlatform.EmailIntake.MailKit"), "*.cs").Select(File.ReadAllText));
        Assert.DoesNotContain("HttpClient", source, StringComparison.Ordinal);
        Assert.DoesNotContain("WebRequest", source, StringComparison.Ordinal);
    }

    /// <summary>EI-C11: the error mapper returns fixed codes, never server text.</summary>
    [Fact]
    public void MailboxErrorMapperTests_NoServerTextInCodes()
    {
        var code = MailboxErrorMapper.Map(new InvalidOperationException("NO [AUTHENTICATIONFAILED] user secret-user@example.com rejected"));
        Assert.Matches("^[A-Z_]+$", code);
        Assert.DoesNotContain("secret", code, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Clean Architecture rules of the email intake component, and EI-C44's no-console rule.</summary>
public sealed class EmailIntakeLayeringTests
{
    /// <summary>Domain references nothing; Application only Domain projects (its own, and the shared fixed destination protections in CredentialHosts.Domain, build-destination-simplification); nothing references Infrastructure except hosts and tests.</summary>
    [Fact]
    public void ReferenceRules()
    {
        var root = Path.Combine(MailKitArchitectureTests.RepoRoot, "src", "EmailIntake");
        var domain = File.ReadAllText(Path.Combine(root, "AgentPlatform.EmailIntake.Domain", "AgentPlatform.EmailIntake.Domain.csproj"));
        Assert.DoesNotContain("<ProjectReference", domain, StringComparison.Ordinal);
        Assert.DoesNotContain("<PackageReference", domain, StringComparison.Ordinal);
        var application = File.ReadAllText(Path.Combine(root, "AgentPlatform.EmailIntake.Application", "AgentPlatform.EmailIntake.Application.csproj"));
        var refs = Regex.Matches(application, "ProjectReference Include=\"([^\"]+)\"").Select(m => Path.GetFileName(m.Groups[1].Value)).ToList();
        Assert.Equal(new[] { "AgentPlatform.CredentialHosts.Domain.csproj", "AgentPlatform.EmailIntake.Domain.csproj" }, refs.OrderBy(r => r, StringComparer.Ordinal).ToArray());
    }

    /// <summary>EI-C44: no Console output in the component.</summary>
    [Fact]
    public void NoConsoleWriteLine()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(MailKitArchitectureTests.RepoRoot, "src", "EmailIntake"), "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("Console.Write", text, StringComparison.Ordinal);
            Assert.DoesNotContain("AddConsole", text, StringComparison.Ordinal);
        }
    }
}
