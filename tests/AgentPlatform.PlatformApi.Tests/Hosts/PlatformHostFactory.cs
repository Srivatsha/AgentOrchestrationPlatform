// File: PlatformHostFactory.cs
// The real Platform API host for the background-service and trigger tests, plus the xunit collection that serializes them.
// Every connection string name the host reads is exported to the test database (AGENTPLATFORM_TEST_DATABASE, never the shared
// development database), the service scheme is given only a freshly generated PUBLIC key, task-hub traffic goes to a private
// Durable Task schema nobody serves, and the background-service switch and intervals are set per factory. Background services
// contend for named leases and poll the whole database, so every host-level test in this project shares ONE non-parallel
// collection, and each factory writes its own switch just before its host is built.

using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>The one non-parallel collection every host-level test of this project belongs to.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PlatformHostCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "PlatformApiHosts";
}

/// <summary>Captures every log entry a host writes, so a test can assert what was audited.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    private readonly List<string> _lines = new();

    /// <summary>Gets a snapshot of every captured line (category, level, message).</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToList();
            }
        }
    }

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => new Capture(this, categoryName);

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class Capture : ILogger
    {
        private readonly CapturedLogs _owner;
        private readonly string _category;

        public Capture(CapturedLogs owner, string category)
        {
            _owner = owner;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_owner._lines)
            {
                _owner._lines.Add($"{_category} {logLevel}: {formatter(state, exception)}");
            }
        }
    }
}

/// <summary>Boots the real Platform API host against the test database.</summary>
public sealed class PlatformHostFactory : WebApplicationFactory<Program>
{
    /// <summary>The generated service key pair. The host only ever receives the PUBLIC half.</summary>
    private static readonly RSA RunnerKey = RSA.Create(2048);

    private readonly bool _backgroundServices;
    private readonly TimeSpan _interval;

    /// <summary>Creates a factory.</summary>
    /// <param name="backgroundServices">Whether the host runs the trigger scheduler and SLA monitor (the lease-guarded background services).</param>
    /// <param name="interval">The poll, sweep, lease retry and lease verification interval used when background services run.</param>
    public PlatformHostFactory(bool backgroundServices, TimeSpan? interval = null)
    {
        _backgroundServices = backgroundServices;
        _interval = interval ?? TimeSpan.FromMilliseconds(300);
        Logs = new CapturedLogs();
    }

    /// <summary>Mints a valid service token (signed with the generated private key; the host only knows the public half).</summary>
    /// <param name="tenantId">The acting tenant; a random one when omitted.</param>
    /// <param name="clientId">The service account client id (build-queue-dispatch tests also use queue-consumer and email-intake).</param>
    /// <returns>The compact JWT.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build the claims the service scheme requires (sub, client_id, a tenant id and token_use=service).
    /// 2. Sign with RS256 using the generated key, with the host's default issuer and audience, valid for two minutes.
    /// </remarks>
    public static string MintServiceToken(Guid? tenantId = null, string clientId = "agent-runner")
    {
        var claims = new[]
        {
            new System.Security.Claims.Claim("sub", clientId),
            new System.Security.Claims.Claim("client_id", clientId),
            new System.Security.Claims.Claim("tenant_id", (tenantId ?? Guid.NewGuid()).ToString()),
            new System.Security.Claims.Claim("token_use", "service"),
        };
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            "agentplatform-agent-runner",
            "agentplatform-platform-api-internal",
            claims,
            DateTime.UtcNow,
            DateTime.UtcNow.AddMinutes(2),
            new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(RunnerKey), Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256));
        return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Gets the log capture attached to this host.</summary>
    public CapturedLogs Logs { get; }

    /// <inheritdoc />
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        // Environment variables, because the host reads these eagerly and its Development appsettings would otherwise name the
        // shared development database and the committed dev public key. Every connection string name the host knows is exported.
        TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "ApprovalsHitl", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
        Environment.SetEnvironmentVariable("ServiceAuth__PublicKeyPem", RunnerKey.ExportSubjectPublicKeyInfoPem());
        Environment.SetEnvironmentVariable("BackgroundServices__Enabled", _backgroundServices ? "true" : "false");
        var interval = _interval.ToString("c");
        Environment.SetEnvironmentVariable("BackgroundServices__Lease__RetryInterval", interval);
        Environment.SetEnvironmentVariable("BackgroundServices__Lease__VerifyInterval", interval);
        Environment.SetEnvironmentVariable("BackgroundServices__TriggerScheduler__PollInterval", interval);
        Environment.SetEnvironmentVariable("BackgroundServices__SlaMonitor__SweepInterval", interval);
        Environment.SetEnvironmentVariable("BackgroundServices__QueueConsumer__PollInterval", interval);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Gateway"] = TestDatabase.ConnectionString(),
            ["ConnectionStrings:WorkflowRegistry"] = TestDatabase.ConnectionString(),
            // A private Durable Task schema nobody serves: runs these tests start stay inert (and a dev worker is never touched).
            ["DurableTask:TaskHubName"] = "AgentPlatformPapiTests",
            ["DurableTask:SchemaName"] = "dtpapitests",
            ["Gateway:Environment"] = "Dev",
        }));
        builder.ConfigureServices(services => services.AddLogging(logging => logging.AddProvider(Logs)));
    }
}
