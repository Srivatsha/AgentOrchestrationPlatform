// File: CallerContext.cs
// The caller context machinery that has no ASP.NET dependency:
//   AuditServiceInfo               the "called side" of every event: machine, process id, service name and version of THIS process.
//   AuditCallerContextBuilder      the explicit builder for contexts outside HTTP (the Runner, background services, the reaper) and the base other
//                                  builders (the ASP.NET one) start from.
//   AuditCallerContextAccessor     the ambient accessor: an explicit scope (AsyncLocal) wins, then an optional HTTP source, then the system fallback
//                                  (PrincipalType Service, ClientId "system:<service>"), so Current is never null and a background job is attributed
//                                  to its own process, not to nobody.

using System.Diagnostics;
using System.Reflection;
using AgentPlatform.Audit.Domain;

namespace AgentPlatform.Audit.Application;

/// <summary>Identifies the process that answers (the called side).</summary>
/// <param name="Machine">The machine name.</param>
/// <param name="ProcessId">The process id.</param>
/// <param name="Service">The logical service name.</param>
/// <param name="Version">The service version.</param>
public sealed record AuditServiceInfo(string Machine, int ProcessId, string Service, string Version)
{
    /// <summary>Captures the information for the running process.</summary>
    /// <param name="serviceName">The configured service name; when blank the entry assembly name is used.</param>
    /// <returns>The information.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Machine name and process id come from the environment.
    /// 2. The service name is the configured one, else the entry assembly name without the AgentPlatform prefix.
    /// 3. The version is the entry assembly's informational version (without build metadata), else its assembly version.
    /// </remarks>
    public static AuditServiceInfo Capture(string? serviceName)
    {
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var name = string.IsNullOrWhiteSpace(serviceName) ? (assembly.GetName().Name ?? "unknown").Replace("AgentPlatform.", string.Empty, StringComparison.Ordinal) : serviceName.Trim();
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = !string.IsNullOrWhiteSpace(info) ? info.Split('+')[0] : assembly.GetName().Version?.ToString() ?? "0.0.0";
        return new AuditServiceInfo(Environment.MachineName, Environment.ProcessId, name, version);
    }
}

/// <summary>Builds caller contexts outside HTTP.</summary>
public sealed class AuditCallerContextBuilder
{
    private readonly AuditServiceInfo _service;

    /// <summary>Creates a builder for this process.</summary>
    /// <param name="service">The called-side information.</param>
    public AuditCallerContextBuilder(AuditServiceInfo service)
    {
        _service = service;
    }

    /// <summary>Builds the context of the platform process itself acting on its own (a reaper sweep, a purge, a start-up read).</summary>
    /// <returns>A Service principal whose client id is <c>system:&lt;service&gt;</c>.</returns>
    public AuditCallerContext ForSystem() => WithCalledSide(new AuditCallerContext
    {
        PrincipalType = AuditPrincipalType.Service,
        ClientId = "system:" + _service.Service,
        TraceId = Activity.Current?.TraceId.ToString(),
    });

    /// <summary>Builds the context of a registered service client acting for a tenant outside HTTP (for example the Runner calling its audit helper).</summary>
    /// <param name="clientId">The service client id (for example <c>agent-runner</c>).</param>
    /// <param name="tenantId">The acting tenant.</param>
    /// <param name="correlationId">An optional correlation id (for example the run id as text).</param>
    /// <returns>The context; the signed host claim is this machine's own name, recorded as reported.</returns>
    public AuditCallerContext ForService(string clientId, Guid? tenantId, string? correlationId = null) => WithCalledSide(new AuditCallerContext
    {
        PrincipalType = AuditPrincipalType.Service,
        ClientId = clientId,
        TenantId = tenantId,
        CorrelationId = correlationId,
        TraceId = Activity.Current?.TraceId.ToString(),
        CallerHostReported = _service.Machine,
    });

    /// <summary>Stamps the called-side fields of this process onto a context.</summary>
    /// <param name="context">The context with its caller-side fields set.</param>
    /// <returns>The context with machine, process id, service and version filled.</returns>
    public AuditCallerContext WithCalledSide(AuditCallerContext context) => context with
    {
        CalledMachine = _service.Machine,
        CalledProcessId = _service.ProcessId,
        CalledService = _service.Service,
        CalledServiceVersion = _service.Version,
    };
}

/// <summary>The ambient accessor: scope, then HTTP source, then system fallback.</summary>
public class AuditCallerContextAccessor : IAuditCallerContextAccessor
{
    private static readonly AsyncLocal<AuditCallerContext?> Scoped = new();

    private readonly AuditCallerContextBuilder _builder;
    private readonly Func<AuditCallerContext?>? _httpSource;

    /// <summary>Creates the accessor.</summary>
    /// <param name="builder">The builder for the system fallback.</param>
    /// <param name="httpSource">An optional source that returns the current HTTP request's context, or null outside a request.</param>
    public AuditCallerContextAccessor(AuditCallerContextBuilder builder, Func<AuditCallerContext?>? httpSource = null)
    {
        _builder = builder;
        _httpSource = httpSource;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: an explicit scope wins; otherwise the HTTP request's context; otherwise the system context of this process.</remarks>
    public AuditCallerContext Current => Scoped.Value ?? _httpSource?.Invoke() ?? _builder.ForSystem();

    /// <inheritdoc/>
    public IDisposable Use(AuditCallerContext context)
    {
        var previous = Scoped.Value;
        Scoped.Value = context;
        return new Restore(previous);
    }

    private sealed class Restore : IDisposable
    {
        private readonly AuditCallerContext? _previous;

        public Restore(AuditCallerContext? previous) => _previous = previous;

        public void Dispose() => Scoped.Value = _previous;
    }
}
