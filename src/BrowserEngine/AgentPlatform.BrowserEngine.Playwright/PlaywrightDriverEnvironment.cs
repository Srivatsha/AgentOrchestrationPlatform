// File: PlaywrightDriverEnvironment.cs
// The environment the Playwright driver is started with (build-browser-engine part 2; BE-C27). The driver is a child of the Runner and inherits the Runner's environment; four
// variables make it print every protocol message, which includes the value of a fill (a secure value): DEBUG with a pw: namespace, PWDEBUG, PW_LOG and DEBUG_FILE (plus the
// internal PWDEBUGIMPL). The engine already refuses to REGISTER when one of them is set in the Runner's environment (BrowserEngineRegistration); this is the second line: right before
// the driver starts, these variables are removed from the process environment the child will inherit, so a variable set late (after registration) still never reaches the driver.
// Only these names are touched; nothing is read into a log.

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>Strips the driver's debug variables from the environment the driver inherits.</summary>
public static class PlaywrightDriverEnvironment
{
    /// <summary>The variables that turn on driver debug output.</summary>
    public static readonly IReadOnlyList<string> DebugVariables = new[] { "DEBUG", "PWDEBUG", "PWDEBUGIMPL", "PW_LOG", "DEBUG_FILE" };

    /// <summary>Removes the debug variables through the given accessors.</summary>
    /// <param name="get">Reads a variable (null when unset).</param>
    /// <param name="set">Sets a variable; null removes it.</param>
    /// <returns>How many variables were removed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each debug variable that is set (DEBUG only when it names a pw: namespace; the others whenever non-empty) remove it.
    /// 2. Count what was removed (the caller logs the count, never a name or value).
    /// </remarks>
    public static int StripDebugVariables(Func<string, string?> get, Action<string, string?> set)
    {
        var removed = 0;
        foreach (var name in DebugVariables)
        {
            var value = get(name);
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (name == "DEBUG" && !value.Contains("pw:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            set(name, null);
            removed++;
        }

        return removed;
    }

    /// <summary>Removes the debug variables from the current process environment.</summary>
    /// <returns>How many variables were removed.</returns>
    public static int StripFromProcess() => StripDebugVariables(Environment.GetEnvironmentVariable, Environment.SetEnvironmentVariable);
}
