// File: BackgroundServicesOffForTests.cs
// Linked into every test project that boots the Platform API host (WebApiGateway, WorkflowRegistry, ApprovalsHitl tests).
// The Platform API runs the trigger scheduler and the SLA escalation sweep as lease-guarded background services, ON by
// default. Those suites test routes and services, not the schedulers, and a scheduler running inside every test host would
// poll (and fire) whatever trigger rows other tests leave in the shared test database. This module initializer runs when the
// test assembly loads, before any host is built, and switches background services OFF for the whole process through the
// environment (the highest-precedence configuration source the hosts read).
//
// The same initializer also supplies the service-token PUBLIC key the Platform API now requires at startup: no key is committed
// (not even a dev one), so a fresh RSA key pair is generated when the test assembly loads and only its public half is exported as
// ServiceAuth__PublicKeyPem (tests that need to mint a service token pass their own key in memory, which overrides this).
// The one project that tests the background
// services (AgentPlatform.PlatformApi.Tests) deliberately does NOT link this file.

using System.Runtime.CompilerServices;
using System.Security.Cryptography;

internal static class BackgroundServicesOffForTests
{
    /// <summary>Sets <c>BackgroundServices__Enabled=false</c> for this test process.</summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        Environment.SetEnvironmentVariable("BackgroundServices__Enabled", "false");
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ServiceAuth__PublicKeyPem")))
        {
            using var rsa = RSA.Create(2048);
            Environment.SetEnvironmentVariable("ServiceAuth__PublicKeyPem", rsa.ExportSubjectPublicKeyInfoPem());
        }
    }
}
