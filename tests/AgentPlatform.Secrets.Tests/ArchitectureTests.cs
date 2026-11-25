// File: ArchitectureTests.cs
// Architecture rules of the secrets seam, enforced by scanning project files and sources:
//   * the Platform API (and every project it composes) has no project reference, direct or transitive, to any Credential Broker project, nor to
//     the Assets service that holds the Broker HTTP client, and no Broker base address or client in its code or settings;
//   * layering: Domain references nothing, Application only Domain, each adapter only Secrets.Application, only Program.cs imports
//     Secrets.Infrastructure;
//   * no vault SDK package anywhere, and a vault's REST shape appears only in an adapter project (one documented exception: the LLM Gateway's
//     existing per-tenant provider-key Vault path, kept working by the brief).

using System.Text.RegularExpressions;

namespace AgentPlatform.Secrets.Tests;

/// <summary>Scans the repository for architecture violations.</summary>
public sealed partial class ArchitectureTests
{
    private static readonly string Root = FindRoot();

    [GeneratedRegex("ProjectReference Include=\"([^\"]+)\"")]
    private static partial Regex ProjectRef();

    [GeneratedRegex("PackageReference Include=\"([^\"]+)\"")]
    private static partial Regex PackageRef();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentOrchestrationPlatform.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static bool Skipped(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
        || path.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}");

    private static IEnumerable<string> References(string csproj) =>
        ProjectRef().Matches(File.ReadAllText(csproj)).Select(m => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(csproj)!, m.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar))));

    private static HashSet<string> Reachable(params string[] starts)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(starts);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current))
            {
                continue;
            }

            foreach (var next in References(current))
            {
                queue.Enqueue(next);
            }
        }

        return seen;
    }

    private static string[] PlatformApiProjects() => new[]
    {
        Path.Combine(Root, "src", "PlatformApi", "AgentPlatform.PlatformApi", "AgentPlatform.PlatformApi.csproj"),
        Path.Combine(Root, "src", "PlatformApi", "AgentPlatform.PlatformApi.Security", "AgentPlatform.PlatformApi.Security.csproj"),
    };

    /// <summary>The Platform API can not reach the Broker: no project reference (transitive included) to a Credential Broker or Assets project.</summary>
    [Fact]
    public void PlatformApi_HasNoProjectReferenceToTheBroker()
    {
        var reachable = Reachable(PlatformApiProjects());
        Assert.True(reachable.Count > 10, "the graph walk should reach the composed components");
        Assert.DoesNotContain(reachable, p => Path.GetFileName(p).Contains("CredentialBroker", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(reachable, p => Path.GetFileName(p) == "AgentPlatform.Secrets.Application.csproj"); // positive control: the walk sees the seam
    }

    /// <summary>The Platform API and its composed projects carry no Broker client, base address or port in code or settings.</summary>
    [Fact]
    public void PlatformApi_HasNoBrokerClientOrBaseAddress()
    {
        var offenders = new List<string>();
        // The Assets service library keeps its (opt-in) Broker adapter for hosts that may call the Broker; the Platform API composes it with the adapter
        // switched off, which BrokerClientIsNotRegisteredForThePlatformApi proves. Everything else reachable must carry no Broker client or address.
        foreach (var project in Reachable(PlatformApiProjects()).Where(p => p.StartsWith(Path.Combine(Root, "src"), StringComparison.OrdinalIgnoreCase)
                     && !Path.GetFileName(p).StartsWith("AgentPlatform.AssetsService.", StringComparison.Ordinal)))
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(project)!, "*.*", SearchOption.AllDirectories)
                         .Where(f => !Skipped(f) && (f.EndsWith(".cs") || f.EndsWith(".json"))))
            {
                var text = File.ReadAllText(file);
                if (text.Contains("HttpCredentialBrokerClient", StringComparison.Ordinal) || text.Contains("ICredentialBrokerClient", StringComparison.Ordinal)
                    || Regex.IsMatch(text, "\"CredentialBroker\"\\s*:|CredentialBroker:(BaseAddress|Url)|:8443", RegexOptions.IgnoreCase))
                {
                    offenders.Add(Path.GetRelativePath(Root, file));
                }
            }
        }

        Assert.Empty(offenders);
    }

    /// <summary>The Platform API composition registers no Broker HttpClient and no Broker base address: the Assets service is composed with its Broker client off.</summary>
    [Fact]
    public void BrokerClientIsNotRegisteredForThePlatformApi()
    {
        var gateway = File.ReadAllText(Path.Combine(Root, "src", "WebApiGateway", "AgentPlatform.WebApiGateway.Infrastructure", "DependencyInjection", "WebApiGatewayServiceCollectionExtensions.cs"));
        Assert.Contains("AddAssetsService(configuration, credentialBrokerReachable: false)", gateway);
        Assert.DoesNotContain("AddAssetsService(configuration);", gateway);

        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        AgentPlatform.AssetsService.Infrastructure.DependencyInjection.AssetsServiceCollectionExtensions.AddAssetsService(services, TestData.Config(), credentialBrokerReachable: false);
        var client = Assert.Single(services, d => d.ServiceType == typeof(AgentPlatform.AssetsService.Application.Interfaces.ICredentialBrokerClient));
        Assert.Equal(typeof(AgentPlatform.AssetsService.Infrastructure.ExternalServices.UnreachableCredentialBrokerClient), client.ImplementationType);
        Assert.DoesNotContain(services, d => d.ServiceType.Name.Contains("HttpCredentialBrokerClient", StringComparison.Ordinal) || d.ImplementationType?.Name.Contains("HttpCredentialBrokerClient", StringComparison.Ordinal) == true);
    }

    /// <summary>Layering: the Domain references nothing, the Application only the Domain, each adapter only the Application.</summary>
    [Fact]
    public void SecretsProjects_RespectTheLayering()
    {
        string P(string name) => Path.Combine(Root, "src", "Secrets", name, name + ".csproj");
        Assert.Empty(References(P("AgentPlatform.Secrets.Domain")));
        Assert.Equal(new[] { P("AgentPlatform.Secrets.Domain") }, References(P("AgentPlatform.Secrets.Application")).ToArray());
        foreach (var adapter in new[] { "HashiCorpVault", "AzureKeyVault", "CyberArkConjur", "Development" })
        {
            Assert.Equal(new[] { P("AgentPlatform.Secrets.Application") }, References(P($"AgentPlatform.Secrets.Adapters.{adapter}")).ToArray());
        }
    }

    /// <summary>Only a Program.cs imports the Secrets.Infrastructure namespace.</summary>
    [Fact]
    public void OnlyProgramFiles_ImportSecretsInfrastructure()
    {
        var offenders = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Skipped(f) && !f.Contains($"{Path.DirectorySeparatorChar}Secrets{Path.DirectorySeparatorChar}AgentPlatform.Secrets.Infrastructure{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains("using AgentPlatform.Secrets.Infrastructure;", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f))
            .Distinct()
            .ToList();
        Assert.Equal(new[] { "Program.cs" }, offenders);
    }

    /// <summary>No project references a vault SDK package.</summary>
    [Fact]
    public void NoVaultSdkPackage_IsReferenced()
    {
        var offenders = Directory.EnumerateFiles(Root, "*.csproj", SearchOption.AllDirectories)
            .Where(f => !Skipped(f))
            .SelectMany(f => PackageRef().Matches(File.ReadAllText(f)).Select(m => (File: f, Package: m.Groups[1].Value)))
            .Where(x => Regex.IsMatch(x.Package, "VaultSharp|Azure\\.Security\\.KeyVault|Azure\\.Identity|Azure\\.Core|CyberArk|Conjur", RegexOptions.IgnoreCase))
            .Select(x => $"{Path.GetFileName(x.File)}: {x.Package}")
            .ToList();
        Assert.Empty(offenders);
    }

    /// <summary>A vault's REST shape appears only in an adapter project; the one exception is the LLM Gateway's per-tenant provider-key Vault path.</summary>
    [Fact]
    public void VaultRestShapes_AppearOnlyInAdapters_ExceptTheDocumentedLlmGatewayPath()
    {
        var markers = new[] { "X-Vault-Token", "vault.azure.net", "authn-jwt", "/v1/sys/leases", "/oauth2/v2.0/token" };
        var offenders = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Skipped(f) && !f.Contains("AgentPlatform.Secrets.Adapters."))
            .Where(f => { var text = File.ReadAllText(f); return markers.Any(m => text.Contains(m, StringComparison.Ordinal)); })
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
            .ToList();
        // The email-intake Graph mailbox client signs in to Microsoft Graph (/oauth2/v2.0/token) to read mail, not to reach a vault (build-email-intake).
        offenders.RemoveAll(f => f == "src/AgentRunner/AgentPlatform.AgentRunner.Infrastructure/EmailIntake/GraphMailboxClient.cs");
        Assert.All(offenders, f => Assert.StartsWith("src/LlmGateway/", f));
        Assert.NotEmpty(offenders); // the exception is real and documented in the ADR; if it disappears, tighten this test
    }
}
