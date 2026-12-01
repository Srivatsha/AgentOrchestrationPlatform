// File: NLogSecurityRoutingTests.cs
// build-scale-baseline, revision cycle 1. Tests over the REAL nlog.config of the three hosts (Platform API, Agent Runner Worker, Credential Broker), with no port,
// database or host:
//   Routing: the loggers that report audit and security FAILURES use ordinary ILogger<T> categories (AuditDeferredQueue, EndpointAudit, the Broker services, the
//   Runner's audit and credential sources). Their Warn-and-above lines must reach the Block security target; lines already routed with final="true" must not be written twice;
//   the HttpClient blackhole rule must still drop Information lines.
//   Log forging: the security target renders JSON, so a CR or LF in a message cannot start a second line.
//   Retention: maxArchiveFiles on the security file really deletes old date-named files (checked against the NLog version in use, with real files).
//   Development console: HostLoggingSetup.Configure applied to a live private LogFactory delivers a line through the console wrapper's rules.
//   Internal log: NLog's own failure log is on, in a separate file, and never on the console.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using System.Text.Json;
using System.Xml.Linq;
using AgentPlatform.HostLogging;
using NLog;
using NLog.Config;
using NLog.Layouts;
using NLog.Targets;
using NLog.Targets.Wrappers;
using Xunit;

/// <summary>Security routing, log-forging, retention, console and internal-log tests for the three hosts' NLog configuration.</summary>
public sealed class NLogSecurityRoutingTests
{
    /// <summary>The real categories of the audit and security failure loggers named in the security review (F1).</summary>
    public static IEnumerable<object[]> FailureCategories() => new[]
    {
        "AgentPlatform.Audit.Infrastructure.AuditDeferredQueue",
        "AgentPlatform.Audit.AspNetCore.EndpointAudit",
        "AgentPlatform.CredentialBroker.Infrastructure.Audit.AuthFailureAuditQueue",
        "AgentPlatform.CredentialBroker.Infrastructure.Audit.BrokerAuditTrail",
        "AgentPlatform.CredentialBroker.Application.Services.CredentialBrokerService",
        "AgentPlatform.CredentialBroker.Application.Services.PolicyEvaluatorService",
        "AgentPlatform.CredentialBroker.Application.Services.LeaseReaperService",
        "AgentPlatform.AgentRunner.Infrastructure.ExternalServices.ConnectorSecretDeliveryAudit",
        "AgentPlatform.AgentRunner.Infrastructure.ExternalServices.RelationalRunnerAudit",
        "AgentPlatform.AgentRunner.Infrastructure.ExternalServices.BrokerDatabaseLoginSource",
        "AgentPlatform.AgentRunner.Infrastructure.ExternalServices.MailboxCredentialSource",
    }.SelectMany(c => AsyncNLogConfigTests.Hosts().Select(h => new object[] { h[0], c }));

    /// <summary>A Warn line from each audit or security failure category reaches the Block security target and the general file, once each.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <param name="category">The logger category.</param>
    /// <remarks>
    /// Steps:
    /// 1. Load the real config with counting targets in place of the File targets.
    /// 2. Log one Info line (reaches only the general file) and one Warn line (reaches security and file) on the category.
    /// 3. After a flush: security has exactly 1, file has exactly 2, audit has 0.
    /// </remarks>
    [Theory]
    [MemberData(nameof(FailureCategories))]
    public void Warn_from_a_failure_logger_reaches_the_Block_security_target(string hostFolder, string category)
    {
        var (factory, counters) = AsyncNLogConfigTests.Load(hostFolder);
        try
        {
            var log = factory.GetLogger(category);
            log.Info("info line");
            log.Warn("warn line");
            factory.Flush(TimeSpan.FromSeconds(30));
            Assert.Equal(1, counters["security"].Count);
            Assert.Equal(2, counters["file"].Count);
            Assert.Equal(0, counters["audit"].Count);
        }
        finally
        {
            factory.Shutdown();
        }
    }

    /// <summary>Lines already routed with final=true are not written twice, and the HttpClient blackhole still drops Information lines.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. A Warn line on the final security rule's logger (a fallback audit-action logger) reaches security exactly once and the file once.
    /// 2. A Warn line on AgentPlatform.Audit (final, audit only) reaches audit once and nothing else.
    /// 3. An Information line on an HttpClient logger reaches nothing; a Warn line on it reaches the file only (the new rule is AgentPlatform.* only).
    /// 4. A Warn line on a Microsoft.* logger reaches the file only.
    /// </remarks>
    [Theory]
    [MemberData(nameof(AsyncNLogConfigTests.Hosts), MemberType = typeof(AsyncNLogConfigTests))]
    public void Final_rules_do_not_double_write_and_other_rules_still_behave(string hostFolder)
    {
        var (factory, counters) = AsyncNLogConfigTests.Load(hostFolder);
        try
        {
            factory.GetLogger("AgentPlatform.RelationalEngine.Infrastructure.Usage.LoggingRelationalUsageRecorder").Warn("usage");
            factory.Flush(TimeSpan.FromSeconds(30));
            Assert.Equal(1, counters["security"].Count);
            Assert.Equal(1, counters["file"].Count);

            factory.GetLogger("AgentPlatform.Audit").Warn("audit");
            factory.Flush(TimeSpan.FromSeconds(30));
            Assert.Equal(1, counters["audit"].Count);
            Assert.Equal(1, counters["security"].Count);
            Assert.Equal(1, counters["file"].Count);

            var http = factory.GetLogger("System.Net.Http.HttpClient.Named.LogicalHandler");
            http.Info("outbound url");
            factory.Flush(TimeSpan.FromSeconds(30));
            Assert.Equal(1, counters["file"].Count);
            http.Warn("http warning");
            factory.GetLogger("Microsoft.AspNetCore.Hosting").Warn("framework warning");
            factory.Flush(TimeSpan.FromSeconds(30));
            Assert.Equal(3, counters["file"].Count);
            Assert.Equal(1, counters["security"].Count);
        }
        finally
        {
            factory.Shutdown();
        }
    }

    /// <summary>Gets the real security File target of a host's config.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <returns>The inner file target of the security wrapper.</returns>
    private static FileTarget SecurityFile(string hostFolder)
    {
        var config = new XmlLoggingConfiguration(AsyncNLogConfigTests.ConfigPath(hostFolder), new LogFactory());
        var wrapper = Assert.IsType<AsyncTargetWrapper>(config.FindTargetByName("security"));
        return Assert.IsType<FileTarget>(wrapper.WrappedTarget);
    }

    /// <summary>A CR or LF in a security message (or an exception) cannot produce a second line.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Render a message made of a request path with embedded CR, LF and a forged second record, plus an exception whose message has line breaks, with the real layout.
    /// 2. The output has no CR or LF at all, parses as one JSON object, and the message round-trips unchanged.
    /// </remarks>
    [Theory]
    [MemberData(nameof(AsyncNLogConfigTests.Hosts), MemberType = typeof(AsyncNLogConfigTests))]
    public void Security_layout_escapes_line_breaks(string hostFolder)
    {
        var layout = SecurityFile(hostFolder).Layout;
        Assert.IsType<JsonLayout>(layout);
        var forged = "GET /x\r\n2026-01-01 00:00:00|INFO|AgentPlatform.Audit|forged\nsecond";
        var evt = new LogEventInfo(LogLevel.Warn, "AgentPlatform.PlatformApi.Security", forged)
        {
            Exception = new InvalidOperationException("line one\r\nline two"),
        };

        var rendered = layout.Render(evt);

        Assert.DoesNotContain('\r', rendered);
        Assert.DoesNotContain('\n', rendered);
        using var doc = JsonDocument.Parse(rendered);
        Assert.Equal(forged, doc.RootElement.GetProperty("message").GetString());
        Assert.Contains("line two", doc.RootElement.GetProperty("exception").GetString());
    }

    /// <summary>Theory data: every host and each of its three file targets with the retention it must enforce.</summary>
    public static IEnumerable<object[]> RetentionCases() => AsyncNLogConfigTests.Hosts().SelectMany(h => new[]
    {
        new object[] { h[0], "file", 14 },
        new object[] { h[0], "security", 400 },
        new object[] { h[0], "audit", 400 },
    });

    /// <summary>maxArchiveFiles on each date-named file target is enforced: old files beyond the limit are deleted.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <param name="targetName">The async wrapper's name (file, security or audit).</param>
    /// <param name="expectedMax">The retention the config must carry.</param>
    /// <remarks>
    /// Steps:
    /// 1. Take the real File target (its retention settings unchanged), assert its configured maximum, and point its folder at a temp folder holding more old
    ///    date-named files than the maximum. (With archiveFileName and archiveEvery set, NLog 6 did NOT delete date-named files: the config has neither.)
    /// 2. Write one line through a private factory and flush, then shut down.
    /// 3. No more than the maximum plus the current file remain.
    /// </remarks>
    [Theory]
    [MemberData(nameof(RetentionCases))]
    public void File_retention_deletes_old_date_named_files(string hostFolder, string targetName, int expectedMax)
    {
        var config0 = new XmlLoggingConfiguration(AsyncNLogConfigTests.ConfigPath(hostFolder), new LogFactory());
        var file = Assert.IsType<FileTarget>(Assert.IsType<AsyncTargetWrapper>(config0.FindTargetByName(targetName)).WrappedTarget);
        Assert.Equal(expectedMax, file.MaxArchiveFiles);
        var template = Assert.IsType<SimpleLayout>(file.FileName).Text;
        Assert.Contains("${shortdate}", template);
        var dir = Path.Combine(Path.GetTempPath(), "nlog-retention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var pattern = template.Replace("${basedir}/logs", dir.Replace('\\', '/'));
        var factory = new LogFactory();
        try
        {
            var old = expectedMax + 20;
            var start = DateTime.UtcNow.Date.AddDays(-old - 5);
            for (var i = 0; i < old; i++)
            {
                var day = start.AddDays(i);
                var path = pattern.Replace("${shortdate}", day.ToString("yyyy-MM-dd"));
                File.WriteAllText(path, "{}\n");
                File.SetLastWriteTimeUtc(path, day.AddHours(12));
            }

            file.FileName = new SimpleLayout(pattern);
            var config = new LoggingConfiguration(factory);
            config.AddRuleForAllLevels(file);
            factory.Configuration = config;
            factory.GetLogger("AgentPlatform.Test").Warn("retention probe");
            factory.Flush(TimeSpan.FromSeconds(30));
            factory.Shutdown();

            var remaining = Directory.GetFiles(dir).Length;
            Assert.True(remaining <= expectedMax + 1, "maxArchiveFiles is not enforced for date-named files: " + remaining + " files remain of " + old);
        }
        finally
        {
            factory.Shutdown();
            Directory.Delete(dir, true);
        }
    }

    /// <summary>The Development helper applied to a live LogFactory delivers a line through the console wrapper's rules, and production adds no console.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Load the real config into a private factory; Configure(factory, false) adds nothing.
    /// 2. Configure(factory, true) adds the async Discard console; swap its inner console target for a counting target.
    /// 3. Log an operational line, a security line (fallback audit logger, mirrored) and an audit line. After a flush the console got the first two and never the audit line.
    /// </remarks>
    [Theory]
    [MemberData(nameof(AsyncNLogConfigTests.Hosts), MemberType = typeof(AsyncNLogConfigTests))]
    public void Configure_on_a_live_factory_wires_the_console_path(string hostFolder)
    {
        var factory = new LogFactory();
        var config = new XmlLoggingConfiguration(AsyncNLogConfigTests.ConfigPath(hostFolder), factory);
        var memory = new MemoryTarget("consoleMemory") { Layout = "${logger}|${message}" };
        factory.Configuration = config;
        try
        {
            HostLoggingSetup.Configure(factory, false);
            Assert.Null(factory.Configuration!.FindTargetByName("console"));

            HostLoggingSetup.Configure(factory, true);
            var console = Assert.IsType<AsyncTargetWrapper>(factory.Configuration!.FindTargetByName("console"));
            Assert.Equal(AsyncTargetWrapperOverflowAction.Discard, console.OverflowAction);
            console.WrappedTarget = memory;
            factory.ReconfigExistingLoggers();

            factory.GetLogger("AgentPlatform.Some.Component").Info("operational");
            factory.GetLogger("AgentPlatform.RelationalEngine.Infrastructure.Usage.LoggingRelationalUsageRecorder").Info("security");
            factory.GetLogger("AgentPlatform.Audit").Info("audit");
            factory.Flush(TimeSpan.FromSeconds(30));

            Assert.Contains("AgentPlatform.Some.Component|operational", memory.Logs);
            Assert.Contains(memory.Logs, l => l.EndsWith("|security"));
            Assert.DoesNotContain(memory.Logs, l => l.Contains("|audit"));
        }
        finally
        {
            factory.Shutdown();
        }
    }

    /// <summary>NLog's internal log reports failures to a file of its own and never to the console.</summary>
    /// <param name="hostFolder">Host folder under src.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read the nlog element's attributes: level Warn, a file path that is none of the log targets' files, console output off.
    /// </remarks>
    [Theory]
    [MemberData(nameof(AsyncNLogConfigTests.Hosts), MemberType = typeof(AsyncNLogConfigTests))]
    public void Internal_log_goes_to_its_own_file_and_not_the_console(string hostFolder)
    {
        var root = XDocument.Load(AsyncNLogConfigTests.ConfigPath(hostFolder)).Root!;
        Assert.Equal("Warn", (string?)root.Attribute("internalLogLevel"));
        var internalFile = (string?)root.Attribute("internalLogFile");
        Assert.NotNull(internalFile);
        Assert.Contains("nlog-internal", internalFile);
        Assert.Equal("false", (string?)root.Attribute("internalLogToConsole"));
        Assert.Equal("false", (string?)root.Attribute("internalLogToConsoleError"));
    }
}
