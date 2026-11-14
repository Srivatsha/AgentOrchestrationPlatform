// File: ServiceTestKeys.cs
// Key material for the Runner's service-token tests (build-platform-api-consolidation). NO key is committed anywhere: one RSA 2048
// key pair is generated when the test run starts and shared by everything in this process. Tests that start the real Worker
// process pass the private half to the child through the ServiceAuth__PrivateKeyPem environment variable, and the in-process
// Platform API-side validator in the test host is given the matching public half.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Security.Cryptography;

/// <summary>RSA keys for service-token tests, generated per test run.</summary>
public static class ServiceTestKeys
{
    private static readonly Lazy<RSA> Generated = new(() => RSA.Create(2048));

    /// <summary>Gets the generated private key (PKCS#8 PEM).</summary>
    public static string GeneratedPrivatePem => Generated.Value.ExportPkcs8PrivateKeyPem();

    /// <summary>Gets the generated public key (SubjectPublicKeyInfo PEM).</summary>
    public static string GeneratedPublicPem => Generated.Value.ExportSubjectPublicKeyInfoPem();
}
