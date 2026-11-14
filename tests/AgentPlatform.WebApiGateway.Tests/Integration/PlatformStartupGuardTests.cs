// File: PlatformStartupGuardTests.cs
// The startup guards of the Platform API's service authentication, proven against the REAL Program (not the small test host
// in PlatformAuthHardeningTests): the host must refuse to start when it is given
//   - private key material in the service configuration (ServiceAuth__PrivateKeyPem): the host may only VALIDATE service tokens;
//   - a service issuer equal to the user issuer (ServiceAuth__Issuer == Jwt__Issuer): the two token families must stay separable.
// Configuration is passed through environment variables because the host reads it eagerly. Environment variables are process
// wide, so these tests run in a collection with parallelization disabled and restore every variable they touch.

namespace AgentPlatform.WebApiGateway.Tests.Integration;

using System.Security.Cryptography;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

using Xunit;

/// <summary>Collection that serializes tests mutating process-wide environment variables with every other test class.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EnvironmentMutatingCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "Environment-mutating startup tests";
}

/// <summary>Real-host startup refusals for bad service key material.</summary>
[Collection(EnvironmentMutatingCollection.Name)]
public sealed class PlatformStartupGuardTests
{
    /// <summary>A real-Program factory that applies the given environment variables for the duration of its startup.</summary>
    private sealed class BadConfigFactory : WebApplicationFactory<Program>
    {
        private readonly Dictionary<string, string?> _environment;

        public BadConfigFactory(Dictionary<string, string?> environment) => _environment = environment;

        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "ApprovalsHitl", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            foreach (var (key, value) in _environment)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                ["DurableTask:TaskHubName"] = "AgentPlatformGatewayHttpTests",
                ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                ["Gateway:Environment"] = "Dev",
            }));
        }
    }

    /// <summary>Boots the real host with the variables, expects startup to throw, and returns the full exception chain text. Restores the environment afterwards.</summary>
    private static string StartAndCaptureFailure(Dictionary<string, string?> environment)
    {
        var touched = environment.Keys.ToList();
        var saved = touched.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        try
        {
            using var factory = new BadConfigFactory(environment);
            var ex = Record.Exception(() => _ = factory.Services);
            Assert.NotNull(ex);
            var chain = new List<string>();
            for (var e = ex; e is not null; e = e.InnerException)
            {
                chain.Add($"{e.GetType().Name}: {e.Message}");
            }

            return string.Join(" | ", chain);
        }
        finally
        {
            foreach (var (key, value) in saved)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }

    private static Dictionary<string, string?> GoodServiceKey() => new()
    {
        ["ServiceAuth__PublicKeyPem"] = RSA.Create(2048).ExportSubjectPublicKeyInfoPem(),
        ["ServiceAuth__Issuer"] = "agentplatform-agent-runner",
        ["ServiceAuth__Audience"] = "agentplatform-platform-api-internal",
    };

    /// <summary>Private key material in ServiceAuth__PrivateKeyPem stops the real host from starting, and the message names the setting.</summary>
    [Fact]
    public void RealHost_RefusesToStart_WhenPrivateKeyPemIsConfigured()
    {
        var environment = GoodServiceKey();
        environment["ServiceAuth__PrivateKeyPem"] = RSA.Create(2048).ExportPkcs8PrivateKeyPem();

        var failure = StartAndCaptureFailure(environment);

        Assert.Contains("ServiceAuth", failure, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", failure, StringComparison.Ordinal);
    }

    /// <summary>A service issuer equal to the user issuer (Jwt__Issuer) stops the real host from starting.</summary>
    [Fact]
    public void RealHost_RefusesToStart_WhenServiceIssuerEqualsUserIssuer()
    {
        const string shared = "shared-issuer-for-both-families";
        var environment = GoodServiceKey();
        environment["Jwt__Issuer"] = shared;
        environment["ServiceAuth__Issuer"] = shared;

        var failure = StartAndCaptureFailure(environment);

        Assert.Contains("issuers", failure, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("InvalidOperationException", failure, StringComparison.Ordinal);
    }
}
