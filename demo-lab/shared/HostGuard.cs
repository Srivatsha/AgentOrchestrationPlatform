// File: HostGuard.cs. Source file linked into the demo lab web apps: environment guard and constant-time compare.
// The demo lab is development-only; these checks keep it from running where it must not. Development only.
using System.Security.Cryptography;
using System.Text;

namespace AgentPlatform.DemoLab.Shared;

/// <summary>Start-up guards shared by the demo lab web apps.</summary>
internal static class HostGuard
{
    /// <summary>
    /// Refuses to run in Production, and outside Development unless DEMOLAB_ALLOW_NON_DEV=1.
    /// Steps: compare the environment name; throw InvalidOperationException with a plain message otherwise.
    /// </summary>
    public static void EnsureAllowedEnvironment(string environmentName, string? allowNonDev)
    {
        if (environmentName.Equals("Production", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The demo lab refuses to run when ASPNETCORE_ENVIRONMENT is Production (unset means Production: set ASPNETCORE_ENVIRONMENT=Development).");
        if (!environmentName.Equals("Development", StringComparison.OrdinalIgnoreCase) && allowNonDev != "1")
            throw new InvalidOperationException($"The demo lab runs only in Development; set DEMOLAB_ALLOW_NON_DEV=1 to run in '{environmentName}'.");
    }

    /// <summary>Constant-time string equality (hashes both sides first so length does not leak).</summary>
    public static bool FixedTimeEquals(string? a, string? b)
    {
        if (a is null || b is null) return false;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));
    }
}
