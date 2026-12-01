// File: HostLoggingSetup.cs
// Shared host logging setup for the three hosts (Platform API, Agent Runner Worker, Credential Broker), linked into each host project (the AgentRunner
// tests reach it through their reference to the Worker project) so there is one copy. It does the two things nlog.config cannot do declaratively (build-scale-baseline, item 1):
//   1. Development-only console: the shipped nlog.config files have NO console target. In Development this adds one asynchronous coloured console target
//      (bounded queue, Discard: a console line is a convenience, never a record) in front of the same rules that feed the general "file" target.
//   2. Flush on shutdown: NLog's async wrappers hold a queue, so the process must call LogManager.Shutdown() before it exits or the last lines are lost.
// NLog only; this class never writes to System.Console directly (the console is an NLog target).

namespace AgentPlatform.HostLogging;

using NLog;
using NLog.Config;
using NLog.Targets;
using NLog.Targets.Wrappers;

/// <summary>Development-only console target and flush-on-exit for a host's NLog configuration.</summary>
public static class HostLoggingSetup
{
    /// <summary>Name of the console target added in Development.</summary>
    public const string ConsoleTargetName = "console";

    /// <summary>Name of the general (non-audit, non-security) file target the console mirrors.</summary>
    public const string GeneralFileTargetName = "file";

    /// <summary>Queue limit of the Development console wrapper.</summary>
    public const int ConsoleQueueLimit = 5000;

    private const string ConsoleLayout = "${longdate}|${level:uppercase=true}|${logger}|trace=${activity:property=TraceId}|span=${activity:property=SpanId}|${message} ${exception:format=tostring}";

    /// <summary>Registers the process-exit and unhandled-exception flush and, in Development, the console target, on the process-wide LogManager.</summary>
    /// <param name="isDevelopment">True when the host environment is Development.</param>
    /// <remarks>
    /// Steps:
    /// 1. Hook AppDomain.ProcessExit to LogManager.Shutdown(), which flushes every async wrapper's queue and closes the files; this covers a graceful stop
    ///    (Ctrl+C, SIGTERM, host.Run returning) and the early-return operator commands.
    /// 2. Hook AppDomain.UnhandledException to the same Shutdown, so an exception thrown while the host is being composed (before the try/finally around Run)
    ///    still flushes what was queued. A Block target on a hung disk can delay that exit by the flush timeout; kill -9 and a power loss are not covered and
    ///    can lose queued lines (Block prevents overflow loss, not crash loss).
    /// 3. Call <see cref="Configure"/> for the Development console.
    /// </remarks>
    public static void Apply(bool isDevelopment)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => LogManager.Shutdown();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => LogManager.Shutdown();
        Configure(LogManager.LogFactory, isDevelopment);
    }

    /// <summary>Adds the Development console to a LogFactory's loaded configuration, and again after every config-file reload.</summary>
    /// <param name="factory">The factory whose configuration is changed (the process-wide one in a host, a private one in a test).</param>
    /// <param name="isDevelopment">True when the host environment is Development; false does nothing.</param>
    /// <remarks>
    /// Steps:
    /// 1. Return at once outside Development: production never gets a console target.
    /// 2. Add the console to the loaded configuration and reconfigure existing loggers when it changed.
    /// 3. Subscribe to ConfigurationChanged so an autoReload of nlog.config (which drops the added target) gets the console again.
    /// </remarks>
    public static void Configure(LogFactory factory, bool isDevelopment)
    {
        if (!isDevelopment)
        {
            return;
        }

        var config = factory.Configuration;
        if (config is not null && AddDevelopmentConsole(config))
        {
            factory.ReconfigExistingLoggers();
        }

        factory.ConfigurationChanged += (_, e) =>
        {
            if (e.ActivatedConfiguration is { } active && AddDevelopmentConsole(active))
            {
                factory.ReconfigExistingLoggers();
            }
        };
    }

    /// <summary>Adds the async console target to a configuration and to every rule that writes to the general file target.</summary>
    /// <param name="config">The NLog configuration.</param>
    /// <returns>True when the configuration changed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Do nothing when a target named "console" already exists (the reload hook calls this repeatedly).
    /// 2. Wrap a coloured console target in an AsyncTargetWrapper with a bounded queue and Discard: a full console never blocks a request thread.
    /// 3. Add it to each rule that already writes to "file". The audit rule (final, audit target only) is never mirrored. Security rules name both
    ///    "security" and "file", so they are mirrored to the console: the console shows security notices in Development only, never audit records.
    /// </remarks>
    public static bool AddDevelopmentConsole(LoggingConfiguration config)
    {
        if (config.FindTargetByName(ConsoleTargetName) is not null)
        {
            return false;
        }

        var console = new ColoredConsoleTarget("consoleInner") { Layout = ConsoleLayout };
        var wrapper = new AsyncTargetWrapper(ConsoleTargetName, console)
        {
            QueueLimit = ConsoleQueueLimit,
            OverflowAction = AsyncTargetWrapperOverflowAction.Discard,
        };
        config.AddTarget(wrapper);
        foreach (var rule in config.LoggingRules.Where(r => r.Targets.Any(t => t.Name == GeneralFileTargetName)).ToList())
        {
            rule.Targets.Add(wrapper);
        }

        return true;
    }
}
