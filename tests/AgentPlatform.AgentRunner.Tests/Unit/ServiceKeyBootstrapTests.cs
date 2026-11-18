// File: ServiceKeyBootstrapTests.cs
// Pins the Runner's service-key startup rule (build-platform-api-consolidation): a configured key wins and nothing is
// generated; in Development, and only there, a missing key is generated once into the dev key directory and reused; outside
// Development a missing key stops startup and writes nothing to disk. Also proves the real Worker host refuses to start in
// Production without a key.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Security.Cryptography;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Extensions.Configuration;

using Xunit;

/// <summary>Tests for <see cref="ServiceKeyBootstrap"/>.</summary>
public sealed class ServiceKeyBootstrapTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "svc-keys-" + Guid.NewGuid().ToString("N"));

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private ConfigurationManager Config(params (string Key, string Value)[] values)
    {
        var manager = new ConfigurationManager();
        manager.AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value));
        return manager;
    }

    /// <summary>Development with no key generates a usable pair, once, and points the path setting at it.</summary>
    [Fact]
    public void Development_WithNoKey_GeneratesAPairOnce_AndReusesIt()
    {
        var first = Config((ServiceKeyBootstrap.DevKeyDirectoryKey, _dir));
        var path = ServiceKeyBootstrap.EnsureConfigured(first, isDevelopment: true);

        Assert.Equal(Path.Combine(_dir, "private.pem"), path);
        Assert.Equal(path, first["ServiceAuth:PrivateKeyPath"]);
        var privatePem = File.ReadAllText(path!);
        var publicPem = File.ReadAllText(Path.Combine(_dir, "public.pem"));
        Assert.Contains("PRIVATE KEY", privatePem);
        Assert.DoesNotContain("PRIVATE KEY", publicPem);
        using (var rsa = RSA.Create())
        {
            rsa.ImportFromPem(privatePem);
            Assert.Equal(publicPem.Trim(), rsa.ExportSubjectPublicKeyInfoPem().Trim());
        }

        var second = Config((ServiceKeyBootstrap.DevKeyDirectoryKey, _dir));
        ServiceKeyBootstrap.EnsureConfigured(second, isDevelopment: true);
        Assert.Equal(privatePem, File.ReadAllText(path!));

        // The generated file really signs: the issuer mints a token with it.
        var issuer = new ServiceTokenIssuer(Microsoft.Extensions.Options.Options.Create(new ServiceAuthOptions { PrivateKeyPath = first["ServiceAuth:PrivateKeyPath"]! }), TimeProvider.System);
        Assert.False(string.IsNullOrEmpty(issuer.Mint(Guid.NewGuid())));
    }

    /// <summary>Outside Development a missing key throws and nothing is written, for every non-Development environment.</summary>
    [Fact]
    public void OutsideDevelopment_WithNoKey_Throws_AndGeneratesNothing()
    {
        var config = Config((ServiceKeyBootstrap.DevKeyDirectoryKey, _dir));
        var ex = Assert.Throws<InvalidOperationException>(() => ServiceKeyBootstrap.EnsureConfigured(config, isDevelopment: false));
        Assert.Contains("ServiceAuth:PrivateKeyPem", ex.Message);
        Assert.False(Directory.Exists(_dir));
        Assert.Null(config["ServiceAuth:PrivateKeyPath"]);
    }

    /// <summary>A path that names no file is not a key: outside Development it still throws.</summary>
    [Fact]
    public void OutsideDevelopment_APathToAMissingFile_Throws()
    {
        var config = Config(("ServiceAuth:PrivateKeyPath", Path.Combine(_dir, "nope.pem")));
        Assert.Throws<InvalidOperationException>(() => ServiceKeyBootstrap.EnsureConfigured(config, isDevelopment: false));
        Assert.False(Directory.Exists(_dir));
    }

    /// <summary>A configured key (inline or file) wins in every environment and nothing is generated.</summary>
    [Fact]
    public void AConfiguredKey_IsUsed_AndNothingIsGenerated()
    {
        var inline = Config(("ServiceAuth:PrivateKeyPem", ServiceTestKeys.GeneratedPrivatePem), (ServiceKeyBootstrap.DevKeyDirectoryKey, _dir));
        Assert.Null(ServiceKeyBootstrap.EnsureConfigured(inline, isDevelopment: true));
        Assert.Null(ServiceKeyBootstrap.EnsureConfigured(inline, isDevelopment: false));
        Assert.False(Directory.Exists(_dir));

        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "k.pem");
        File.WriteAllText(file, ServiceTestKeys.GeneratedPrivatePem);
        var byFile = Config(("ServiceAuth:PrivateKeyPath", file));
        Assert.Null(ServiceKeyBootstrap.EnsureConfigured(byFile, isDevelopment: false));
    }

    /// <summary>The real Worker process, started in Production with no key, exits at startup naming the missing key and writes no key file.</summary>
    [Fact]
    public async Task TheRealWorkerHost_InProduction_WithoutAKey_RefusesToStart()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AgentOrchestrationPlatform.sln")))
        {
            root = root.Parent;
        }

        var dll = Path.Combine(root!.FullName, "src", "AgentRunner", "AgentPlatform.AgentRunner.Worker", "bin", "Debug", "net8.0", "AgentPlatform.AgentRunner.Worker.dll");
        Assert.True(File.Exists(dll), "The Worker must be built (the test project references it).");

        var info = new System.Diagnostics.ProcessStartInfo("dotnet", $"\"{dll}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.Environment["DOTNET_ENVIRONMENT"] = "Production";
        info.Environment["ConnectionStrings__AgentRunner"] = TestDatabase.ConnectionString("Connect Timeout=5;");
        info.Environment["ConnectionStrings__Tenancy"] = TestDatabase.ConnectionString("Connect Timeout=5;");
        info.Environment["ServiceAuth__DevKeyDirectory"] = _dir;
        info.Environment.Remove("ServiceAuth__PrivateKeyPem");

        using var process = System.Diagnostics.Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(cts.Token);

        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("No service-token private key is configured", await stderr + await stdout);
        Assert.False(Directory.Exists(_dir));
    }
}
