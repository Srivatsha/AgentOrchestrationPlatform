// File: ProcessProbe.cs
// Finds processes by what is in their command line (Windows: Win32_Process through PowerShell), so the containment and lifecycle tests can prove that no browser process that
// uses a session's profile folder exists after the session closed or the Runner died (BE-C39, BE-C41, BE-C42). The command line of a process is read, never logged by the engine.

using System.Diagnostics;

namespace AgentPlatform.BrowserEngine.Tests.TestSupport;

/// <summary>Reads process command lines.</summary>
public static class ProcessProbe
{
    /// <summary>Gets the command lines of every process whose command line contains the text.</summary>
    /// <param name="fragment">The text to look for (a profile folder path).</param>
    /// <returns>The matching command lines.</returns>
    public static IReadOnlyList<string> CommandLinesContaining(string fragment)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Array.Empty<string>();
        }

        var escaped = fragment.Replace("'", "''", StringComparison.Ordinal);
        var script = $"Get-CimInstance Win32_Process | Where-Object {{ $_.CommandLine -and $_.CommandLine.Contains('{escaped}') }} | ForEach-Object {{ $_.CommandLine }}";
        using var process = Process.Start(new ProcessStartInfo("powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(30_000);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => !l.Contains("Get-CimInstance", StringComparison.Ordinal)).ToList();
    }

    /// <summary>Kills every process whose command line contains the text (the browser and its helpers of one profile folder), the way a crash or an operator kill would.</summary>
    /// <param name="fragment">The text to look for (a profile folder path).</param>
    /// <returns>True when a kill was attempted (Windows only).</returns>
    /// <remarks>Steps: ask Win32_Process for the matching process ids, then stop each with Stop-Process -Force; the probe's own PowerShell is excluded by its command text.</remarks>
    public static bool KillProcessesContaining(string fragment)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var escaped = fragment.Replace("'", "''", StringComparison.Ordinal);
        var script = $"Get-CimInstance Win32_Process | Where-Object {{ $_.CommandLine -and $_.CommandLine.Contains('{escaped}') -and -not $_.CommandLine.Contains('Get-CimInstance') }} | ForEach-Object {{ Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }}";
        using var process = Process.Start(new ProcessStartInfo("powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-Command", script })
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit(30_000);
        return true;
    }

    /// <summary>Waits until no process has the fragment in its command line, or the time ends.</summary>
    /// <param name="fragment">The text to look for.</param>
    /// <param name="timeout">How long to wait.</param>
    /// <returns>True when none remains.</returns>
    public static async Task<bool> WaitUntilGoneAsync(string fragment, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (CommandLinesContaining(fragment).Count == 0)
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(500);
        }
    }
}
