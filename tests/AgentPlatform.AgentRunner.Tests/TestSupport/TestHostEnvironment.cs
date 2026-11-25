// File: TestHostEnvironment.cs
// SE-D04 (build-destination-simplification, revision cycle 1): the Runner's fixed protections (loopback only in Development), its mailbox policy, its relational engine and its login source
// read the environment from the registered IHostEnvironment ONLY (else Production); no configuration key "environment" and no composition parameter can make a host Development. A test that
// composes the Runner as a Development host (to reach its loopback test servers) registers this, exactly as the Worker's generic host does.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>A fixed host environment for composed test containers.</summary>
public sealed class TestHostEnvironment : IHostEnvironment
{
    /// <summary>Creates the environment.</summary>
    /// <param name="name">The environment name (for example Development).</param>
    public TestHostEnvironment(string name) => EnvironmentName = name;

    /// <inheritdoc/>
    public string EnvironmentName { get; set; }

    /// <inheritdoc/>
    public string ApplicationName { get; set; } = "AgentRunner.Tests";

    /// <inheritdoc/>
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    /// <inheritdoc/>
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

/// <summary>Registers a test host environment.</summary>
public static class TestHostEnvironmentExtensions
{
    /// <summary>Registers <see cref="TestHostEnvironment"/> as the container's IHostEnvironment.</summary>
    /// <param name="services">The services.</param>
    /// <param name="name">The environment name.</param>
    /// <returns><paramref name="services"/>.</returns>
    public static IServiceCollection AddTestHostEnvironment(this IServiceCollection services, string name) =>
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(name));
}
