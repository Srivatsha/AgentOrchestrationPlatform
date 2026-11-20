// File: ContainmentTests.cs
// BE-C41: process containment. A host process (the containment probe) launches a real session and is KILLED with Process.Kill, which gives it no chance to clean up. The engine put
// the host into a kill-on-close job object, so the operating system must end the Playwright driver and every browser process of the session within seconds: none may still carry the
// session's profile folder in its command line. Windows only (on Linux the container is the containment; the test is then SKIPPED with a reason, never a silent pass).

using System.Diagnostics;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Proves the browser dies with its host.</summary>
[Collection("browser-live")]
public sealed class ContainmentTests
{
    /// <summary>Finds the built containment probe host next to the test build output.</summary>
    private static string ProbeDll()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "AgentPlatform.BrowserEngine.ContainmentProbe", "bin", configuration, "net8.0", "AgentPlatform.BrowserEngine.ContainmentProbe.dll");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("The containment probe was not built.");
    }

    /// <summary>The browser and its driver die within 15 seconds of the host being killed.</summary>
    [WindowsLiveFact]
    public async Task BrowserDiesWithTheRunner()
    {
        var work = Path.Combine(Path.GetTempPath(), "be-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var ready = Path.Combine(work, "ready.txt");
        var start = new ProcessStartInfo("dotnet", new[] { ProbeDll(), LiveSupport.BrowsersPath, work, ready }) { UseShellExecute = false, CreateNoWindow = true };
        using var probe = Process.Start(start)!;
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (!File.Exists(ready) && DateTime.UtcNow < deadline && !probe.HasExited)
            {
                await Task.Delay(250);
            }

            Assert.True(File.Exists(ready), "the probe never launched a session");
            await Task.Delay(300);
            var parts = (await File.ReadAllTextAsync(ready)).Split('|');
            var profile = parts[0];
            Assert.Equal("True", parts[1]);
            Assert.NotEmpty(ProcessProbe.CommandLinesContaining(profile));

            probe.Kill(entireProcessTree: false);
            await probe.WaitForExitAsync();
            Assert.True(await ProcessProbe.WaitUntilGoneAsync(profile, TimeSpan.FromSeconds(15)), "a browser process outlived its host");
        }
        finally
        {
            if (!probe.HasExited)
            {
                probe.Kill(entireProcessTree: true);
            }

            try
            {
                Directory.Delete(work, true);
            }
            catch (IOException)
            {
                // the OS temp cleanup removes it
            }
        }
    }
}
