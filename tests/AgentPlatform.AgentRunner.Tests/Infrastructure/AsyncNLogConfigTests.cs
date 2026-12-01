// File: AsyncNLogConfigTests.cs
// build-scale-baseline, item 1 (async NLog). Two kinds of test over the REAL nlog.config of all three hosts (Platform API, Agent Runner Worker,
// Credential Broker), with no port, database or host:
//   Config shape: every File target sits inside an AsyncWrapper with a bounded queue; the general "file" target is Discard; the "audit" and "security"
//   targets are Block; no rule routes an audit or security logger to anything but Block targets (plus the general file copy); production has no console
//   target; the Development helper adds exactly one async Discard console and never mirrors the audit feed to it.
//   Burst behaviour: the real config is loaded into a private LogFactory with each inner File target swapped for a slow counting target, then a burst of
//   log calls proves a Discard target is bounded and never blocks the caller, and a Block target loses nothing.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using System.Diagnostics;
using System.Xml.Linq;
using AgentPlatform.HostLogging;
using NLog;
using NLog.Config;
using NLog.Targets;
using NLog.Targets.Wrappers;
using Xunit;

/// <summary>Config-shape and burst tests for the three hosts' async NLog configuration.</summary>
public sealed class AsyncNLogConfigTests
{
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XNamespace Nlog = "http://www.nlog-project.org/schemas/NLog.xsd";

    /// <summary>The three host configs, by host folder.</summary>
    public static IEnumerable<object[]> Hosts() => new[]
    {
        new object[] { "PlatformApi/AgentPlatform.PlatformApi" },
        new object[] { "AgentRunner/AgentPlatform.AgentRunner.Worker" },
        new object[] { "CredentialBroker/AgentPlatform.CredentialBroker.Api" },
    };

    /// <summary>Finds a host's nlog.config in the source tree.</summary>
    /// <param name="hostFolder">Folder under src.</param>
    /// <returns>The absolute path.</returns>
    internal static string ConfigPath(string hostFolder)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", hostFolder.Replace('/', Path.DirectorySeparatorChar), "nlog.config");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("nlog.config for " + hostFolder + " not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Returns the type attribute of a target element.</summary>
    /// <param name="e">The target element.</param>
    /// <returns>The xsi:type value.</returns>
    private static string TypeOf(XElement e) => (string?)e.Attribute(Xsi + "type") ?? string.Empty;

    /// <summary>Every File target is wrapped in an async wrapper with a bounded queue, and the drop policy is Discard for the general file, Block for audit and security.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read the XML. Every top-level target under targets must be an AsyncWrapper with queueLimit between 1 and 100000.
    /// 2. The wrapper named file is Discard; audit and security are Block; each wraps exactly one File target.
    /// 3. No target of any type is a console target.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void Targets_are_async_bounded_with_the_expected_overflow_action(string hostFolder)
    {
        var doc = XDocument.Load(ConfigPath(hostFolder));
        var targets = doc.Root!.Element(Nlog + "targets")!.Elements(Nlog + "target").ToList();

        Assert.All(targets, t =>
        {
            Assert.Equal("AsyncWrapper", TypeOf(t));
            var limit = int.Parse((string?)t.Attribute("queueLimit") ?? "0");
            Assert.InRange(limit, 1, 100000);
            Assert.Equal("File", TypeOf(Assert.Single(t.Elements(Nlog + "target"))));
        });
        var byName = targets.ToDictionary(t => (string)t.Attribute("name")!, t => (string?)t.Attribute("overflowAction"));
        Assert.Equal("Discard", byName["file"]);
        Assert.Equal("Block", byName["audit"]);
        Assert.Equal("Block", byName["security"]);
        Assert.Equal(3, byName.Count);
        Assert.DoesNotContain(doc.Descendants(Nlog + "target"), t => TypeOf(t).Contains("Console", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>No audit or security logger can reach a Discard target alone, and the audit feed reaches no other target.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Take every rule whose logger name mentions Audit or Security (including the two fallback audit-action loggers).
    /// 2. Each must write to at least one Block target; AgentPlatform.Audit must write only to audit and be final.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void Audit_and_security_rules_use_only_Block_targets_as_their_record(string hostFolder)
    {
        var doc = XDocument.Load(ConfigPath(hostFolder));
        var block = doc.Root!.Element(Nlog + "targets")!.Elements(Nlog + "target")
            .Where(t => (string?)t.Attribute("overflowAction") == "Block").Select(t => (string)t.Attribute("name")!).ToHashSet();
        var rules = doc.Root!.Element(Nlog + "rules")!.Elements(Nlog + "logger")
            .Where(r => ((string?)r.Attribute("name") ?? "").Contains("Audit") || ((string?)r.Attribute("name") ?? "").Contains("Security") || ((string?)r.Attribute("name") ?? "").Contains("UsageRecorder")).ToList();

        Assert.True(rules.Count >= 3, "expected the audit rule and the fallback audit-action rules");
        Assert.All(rules, r => Assert.Contains(((string)r.Attribute("writeTo")!).Split(','), w => block.Contains(w)));
        var audit = Assert.Single(rules, r => (string?)r.Attribute("name") == "AgentPlatform.Audit");
        Assert.Equal("audit", (string?)audit.Attribute("writeTo"));
        Assert.Equal("true", (string?)audit.Attribute("final"));
    }

    /// <summary>The Development helper adds one async Discard console to the general-file rules only.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Load the real config: no console target. Call AddDevelopmentConsole: one async Discard wrapper named console, bounded.
    /// 2. The audit rule is untouched, general-file rules gained the console, and a second call changes nothing.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void Development_console_is_async_discard_and_never_mirrors_the_audit_feed(string hostFolder)
    {
        var config = new XmlLoggingConfiguration(ConfigPath(hostFolder), new LogFactory());
        Assert.Null(config.FindTargetByName("console"));

        Assert.True(HostLoggingSetup.AddDevelopmentConsole(config));
        var console = Assert.IsType<AsyncTargetWrapper>(config.FindTargetByName("console"));
        Assert.Equal(AsyncTargetWrapperOverflowAction.Discard, console.OverflowAction);
        Assert.Equal(HostLoggingSetup.ConsoleQueueLimit, console.QueueLimit);
        Assert.IsType<ColoredConsoleTarget>(console.WrappedTarget);
        var audit = config.LoggingRules.Single(r => r.LoggerNamePattern == "AgentPlatform.Audit");
        Assert.DoesNotContain(audit.Targets, t => t.Name == "console");
        Assert.Contains(config.LoggingRules, r => r.LoggerNamePattern == "*" && r.Targets.Any(t => t.Name == "console"));
        Assert.False(HostLoggingSetup.AddDevelopmentConsole(config));
    }

    /// <summary>Counts delivered events and takes a fixed time per event, like a slow disk.</summary>
    internal sealed class SlowCountingTarget : TargetWithLayout
    {
        private long _count;

        /// <summary>Events delivered so far.</summary>
        public long Count => Interlocked.Read(ref _count);

        /// <summary>Records one event after a short busy wait.</summary>
        /// <param name="logEvent">The event.</param>
        /// <remarks>
        /// Steps:
        /// 1. Busy-wait 0.1 ms, so the target is far slower than a tight logging loop (a slow disk).
        /// 2. Increment the delivered counter atomically.
        /// </remarks>
        protected override void Write(LogEventInfo logEvent)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromMilliseconds(0.1))
            {
            }

            Interlocked.Increment(ref _count);
        }
    }

    /// <summary>Loads the real config into a private factory, with every inner File target replaced by a slow counting target.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <returns>The factory and the counters by wrapper name.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Load the host's real nlog.config into a new private LogFactory (no global state touched).
    /// 2. For every AsyncTargetWrapper, replace its inner File target by a SlowCountingTarget and remember it under the wrapper's name.
    /// 3. Activate the configuration on the factory and return both.
    /// </remarks>
    internal static (LogFactory Factory, Dictionary<string, SlowCountingTarget> Counters) Load(string hostFolder)
    {
        var factory = new LogFactory();
        var config = new XmlLoggingConfiguration(ConfigPath(hostFolder), factory);
        var counters = new Dictionary<string, SlowCountingTarget>();
        foreach (var wrapper in config.AllTargets.OfType<AsyncTargetWrapper>())
        {
            var counter = new SlowCountingTarget { Name = wrapper.Name + "Counter" };
            wrapper.WrappedTarget = counter;
            counters[wrapper.Name] = counter;
        }

        factory.Configuration = config;
        return (factory, counters);
    }

    /// <summary>A burst on the Discard general file never blocks the caller and is bounded; a burst on the Block targets loses nothing.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Load the real config with slow inner targets (0.1 ms per line, far below the burst rate).
    /// 2. Discard: 100,000 operational lines. The caller finishes within 5 seconds (a blocked caller at 0.1 ms a line would wait 10 s or more; the bound is
    ///    loose on purpose so a slow CI machine does not flake), and after a flush the file delivered fewer lines than were sent but at least one (bounded, not empty).
    /// 3. Block: 15,000 audit lines and 15,000 fallback-security lines. After a flush every one was delivered, and the callers were slowed (blocked), not dropped.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void Burst_never_blocks_a_Discard_target_and_never_loses_a_Block_line(string hostFolder)
    {
        var (factory, counters) = Load(hostFolder);
        try
        {
            const int general = 100000;
            var log = factory.GetLogger("AgentPlatform.Some.Component");
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < general; i++)
            {
                log.Info("operational line {Index}", i);
            }

            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "a Discard target must not block the caller; took " + sw.Elapsed);
            factory.Flush(TimeSpan.FromSeconds(60));
            Assert.InRange(counters["file"].Count, 1, general - 1);

            const int required = 15000;
            var audit = factory.GetLogger("AgentPlatform.Audit");
            var security = factory.GetLogger("AgentPlatform.RelationalEngine.Infrastructure.Usage.LoggingRelationalUsageRecorder");
            for (var i = 0; i < required; i++)
            {
                audit.Info("audit record {Index}", i);
                security.Info("usage record {Index}", i);
            }

            factory.Flush(TimeSpan.FromSeconds(120));
            Assert.Equal(required, counters["audit"].Count);
            Assert.Equal(required, counters["security"].Count);
        }
        finally
        {
            factory.Shutdown();
        }
    }

    /// <summary>Shutdown flushes what is still queued in an async wrapper.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Queue a few thousand audit lines on the slow Block target without flushing.
    /// 2. Call LogFactory.Shutdown, which is what LogManager.Shutdown does on process exit, and assert every line was delivered.
    /// </remarks>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void Shutdown_flushes_the_async_queue(string hostFolder)
    {
        var (factory, counters) = Load(hostFolder);
        var audit = factory.GetLogger("AgentPlatform.Audit");
        for (var i = 0; i < 3000; i++)
        {
            audit.Info("audit record {Index}", i);
        }

        factory.Shutdown();
        Assert.Equal(3000, counters["audit"].Count);
    }
}
