// File: Program.cs
// The containment probe (BE-C41): launches one browser session through the REAL Playwright engine, writes the session's profile folder to the file named by the third argument
// (the signal that the browser is up; no console output is used), and then waits for ever. The containment test kills THIS process with Process.Kill and checks that the driver and
// every browser process of the session die with it, because the engine put the process into a kill-on-close job object. Arguments: browsers folder, work folder, ready file.

using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Playwright;
using Microsoft.Extensions.Logging.Abstractions;

var engine = new PlaywrightBrowserEngine(new BrowserEngineOptions { BrowsersPath = args[0], WorkRoot = args[1] }, new BrowserEnvironment("Test"), NullLogger<PlaywrightBrowserEngine>.Instance);
var profile = Path.Combine(args[1], "p" + Guid.NewGuid().ToString("N"));
var policy = new BrowserEgressPolicy(new[] { "allowed.test" }, new[] { "allowed.test" }, new[] { 443 }, false);
var request = new BrowserLaunchRequest("probe", profile, "127.0.0.1", 9, "u", "p", BrowserKind.Chromium, false, false, policy, new EgressObserver(), 4);
await using var session = await engine.LaunchAsync(request, CancellationToken.None);
File.WriteAllText(args[2], profile + "|" + BrowserProcessJob.IsActive);
await Task.Delay(Timeout.Infinite);
