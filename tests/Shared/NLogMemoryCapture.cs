// File: NLogMemoryCapture.cs
// Test support shared by the host boot tests (build-opentelemetry security control T6, review item QA-3). Unlike SentinelCapture (an ILogger
// provider that sees every message BEFORE NLog's rules), this attaches an NLog MemoryTarget to the rules of the host's REAL nlog.config AFTER
// the host booted through its real NLog path, so it records exactly what the console and file targets would write. A variant lowers every
// target-bearing rule to Trace (an operator troubleshooting), and an option removes the config's "System.Net.Http.HttpClient.*" suppression
// rule so the positive canary can show that the code-level protection alone also holds. Link this file into a test project.

using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using NLog;
using NLog.Config;
using NLog.Targets;

/// <summary>An NLog memory target attached to a running host's real configuration; disposing restores the configuration.</summary>
internal sealed class NLogMemoryCapture : IDisposable
{
    /// <summary>The header value the canary client sends; it must be redacted wherever the header name is logged.</summary>
    public const string CanaryHeaderValue = "SENTINEL-CANARY-456";

    private readonly MemoryTarget _target = new("sentinelMemory") { Layout = "${level:uppercase=true}|${logger}|${message} ${exception:format=tostring}" };
    private readonly List<(LoggingRule Rule, LogLevel[] Levels)> _changed = new();
    private readonly List<LoggingRule> _removed = new();
    private readonly LoggingConfiguration _config;

    /// <summary>Attaches the memory target to the current NLog configuration.</summary>
    /// <param name="lowerToTrace">True to enable Trace and Debug on every rule that writes somewhere (operator troubleshooting).</param>
    /// <param name="removeHttpClientRule">True to remove the config's suppression rule for the HttpClient loggers.</param>
    /// <remarks>
    /// Steps:
    /// 1. Take the configuration the host loaded (it must exist: the host booted through NLog).
    /// 2. Add the memory target to every rule that already has targets, so it sees what the console and file targets see.
    /// 3. Optionally enable Trace to Fatal on those rules, and optionally remove the target-less HttpClient suppression rule.
    /// 4. Reconfigure existing loggers so the changes apply to loggers the host already created.
    /// </remarks>
    public NLogMemoryCapture(bool lowerToTrace, bool removeHttpClientRule)
    {
        _config = LogManager.Configuration ?? throw new InvalidOperationException("The host did not load an NLog configuration.");
        _config.AddTarget(_target);
        foreach (var rule in _config.LoggingRules.ToList())
        {
            if (rule.Targets.Count == 0)
            {
                if (removeHttpClientRule && rule.LoggerNamePattern.StartsWith("System.Net.Http.HttpClient", StringComparison.Ordinal))
                {
                    _config.LoggingRules.Remove(rule);
                    _removed.Add(rule);
                }

                continue;
            }

            rule.Targets.Add(_target);
            if (lowerToTrace)
            {
                _changed.Add((rule, rule.Levels.ToArray()));
                rule.EnableLoggingForLevels(LogLevel.Trace, LogLevel.Fatal);
            }
        }

        LogManager.ReconfigExistingLoggers();
    }

    /// <summary>Everything the real targets would have written since attachment.</summary>
    /// <returns>The rendered lines.</returns>
    public IReadOnlyList<string> Lines() => _target.Logs.ToList();

    /// <summary>Calls a fresh, unregistered named client with a canary header so HttpClient logging output exists to inspect.</summary>
    /// <param name="services">The host's services.</param>
    /// <returns>A task that completes when the (expected to fail) call has finished.</returns>
    public static async Task ExerciseCanaryClientAsync(IServiceProvider services)
    {
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient("nlog-canary-client");
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:8699/canary");
        request.Headers.TryAddWithoutValidation("X-Vault-Token", CanaryHeaderValue);
        try
        {
            using var response = await client.SendAsync(request);
        }
        catch (HttpRequestException)
        {
            // Nothing listens on the port: the request line and header logging happen before the connection attempt.
        }
    }

    /// <summary>Detaches the memory target and restores the rules this capture changed.</summary>
    public void Dispose()
    {
        foreach (var rule in _config.LoggingRules)
        {
            rule.Targets.Remove(_target);
        }

        foreach (var (rule, levels) in _changed)
        {
            rule.DisableLoggingForLevels(LogLevel.Trace, LogLevel.Fatal);
            foreach (var level in levels)
            {
                rule.EnableLoggingForLevel(level);
            }
        }

        foreach (var rule in _removed)
        {
            _config.LoggingRules.Insert(0, rule);
        }

        LogManager.ReconfigExistingLoggers();
    }
}
