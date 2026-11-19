// File: BrowserEngineRegistration.cs
// Decides, once at Runner start, whether the Browser engine is REGISTERED in this process (BE-C27, BE-C46). A registered engine is what makes the catalog mark the 24
// operations Available (through the connector registry decorator) and what lets the runtime launch; an unregistered one leaves every operation refused ENGINE_NOT_AVAILABLE.
// The engine is NOT registered when:
//   * the operator has not enabled it (BrowserEngine:Enabled, default false: deny by default);
//   * the driver's debug output is on in the Runner environment (DEBUG contains pw:, or PWDEBUG, PW_LOG or DEBUG_FILE is set): the driver would print every protocol message,
//     including anything typed, so the engine refuses to run and an error is logged (BE-C27);
//   * an upstream proxy is configured (not supported in this release: chaining loses IP pinning, R5, E6);
//   * the version-locked browsers are not installed (they are never downloaded at run time, BE-C46).
// The check is pure over an environment reader, so the tests drive every variable.

using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;

/// <summary>The outcome of the registration check.</summary>
public sealed class BrowserEngineRegistration
{
    private static readonly string[] DebugVariables = { "PWDEBUG", "PW_LOG", "DEBUG_FILE" };

    /// <summary>Evaluates the registration.</summary>
    /// <param name="engine">The engine (browsers installed or not).</param>
    /// <param name="options">The operator options.</param>
    /// <param name="readEnvironment">Reads an environment variable (null when unset).</param>
    /// <param name="logger">Logger; a refusal is logged at Error without naming a value.</param>
    public BrowserEngineRegistration(IBrowserEngine engine, BrowserEngineOptions options, Func<string, string?> readEnvironment, ILogger<BrowserEngineRegistration> logger)
    {
        Reason = options.Enabled ? DebugReason(readEnvironment) : "DISABLED";
        if (Reason is null && !string.IsNullOrWhiteSpace(options.UpstreamProxy))
        {
            Reason = "UPSTREAM_PROXY";
        }

        if (Reason is null && !engine.IsAvailable(out var missing))
        {
            Reason = missing ?? "BROWSERS_MISSING";
        }

        if (Reason == "DISABLED")
        {
            logger.LogInformation("The Browser engine is not enabled on this runner (BrowserEngine:Enabled is false): the browser operations stay unavailable here.");
        }
        else if (Reason is "DEBUG_ENVIRONMENT" or "UPSTREAM_PROXY")
        {
            logger.LogError("The Browser engine is not registered ({Reason}): the browser operations stay unavailable on this runner.", Reason);
        }
        else if (Reason is not null)
        {
            logger.LogWarning("The Browser engine is not registered ({Reason}): install the version-locked browsers (scripts/install-browsers.ps1); the browser operations stay unavailable on this runner.", Reason);
        }
    }

    /// <summary>True when the engine is registered and can launch sessions.</summary>
    public bool IsRegistered => Reason is null;

    /// <summary>The fixed reason code when not registered (DISABLED, DEBUG_ENVIRONMENT, UPSTREAM_PROXY, BROWSERS_MISSING), else null.</summary>
    public string? Reason { get; }

    /// <summary>Returns DEBUG_ENVIRONMENT when the driver's debug output is on.</summary>
    /// <param name="readEnvironment">Reads an environment variable.</param>
    /// <returns>The reason, or null when none of the variables is set.</returns>
    public static string? DebugReason(Func<string, string?> readEnvironment)
    {
        if (readEnvironment("DEBUG") is { } debug && debug.Contains("pw:", StringComparison.OrdinalIgnoreCase))
        {
            return "DEBUG_ENVIRONMENT";
        }

        return DebugVariables.Any(v => !string.IsNullOrEmpty(readEnvironment(v))) ? "DEBUG_ENVIRONMENT" : null;
    }
}
