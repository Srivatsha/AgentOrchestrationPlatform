// File: HostLoggingSetup.cs
// Shared host logging setup for the three hosts (Platform API, Agent Runner Worker, Credential Broker), linked into each host project (and into the logging
// tests) so there is one copy. It does the two things nlog.config cannot do declaratively (build-scale-baseline, item 1):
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

    /// <summary>Registers the process-exit flush and, in Development, the console target.</summary>
    /// <param name="isDevelopment">True when the host environment is Development.</param>
    /// <remarks>
    /// Steps:
    /// 1. Hook AppDomain.ProcessExit to LogManager.Shutdown(), which flushes every async wrapper's queue and closes the files; this covers a graceful stop
    ///    (Ctrl+C, SIGTERM, host.Run returning) and the early-return operator commands.
    /// 2. In Development only, add the console target to the loaded configuration, and add it again after a config-file reload.
    /// </remarks>
    public static void Apply(bool isDevelopment)
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => LogManager.Shutdown();
        if (!isDevelopment)
        {
            return;
        }

        var config = LogManager.Configuration;
        if (config is not null && AddDevelopmentConsole(config))
        {
            LogManager.ReconfigExistingLoggers();
        }

        LogManager.ConfigurationChanged += (_, e) =>
        {
            if (e.ActivatedConfiguration is { } active && AddDevelopmentConsole(active))
            {
                LogManager.ReconfigExistingLoggers();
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
    /// 3. Add it to each rule that already writes to "file". Audit and security rules never write to "file"-only sinks the console should not see, so they
    ///    are untouched unless they also name "file".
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
