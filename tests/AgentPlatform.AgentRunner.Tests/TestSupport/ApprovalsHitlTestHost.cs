// File: ApprovalsHitlTestHost.cs
// A REAL, separate-port Kestrel host composing build-approvals-hitl's own real Application +
// Infrastructure + Api.Endpoints code (never a fake/mock IApprovalTaskService) - built by THIS
// test project's own composition root rather than by reusing ApprovalsHitl.Api's own Program.cs,
// for exactly one, disclosed reason: HttpApprovalTaskServiceClient.cs's own header documents that
// ApprovalsHitl.Api's Program.cs wires app.UseTenantResolution() but never wires any
// authentication middleware, so every real request to its endpoints resolves no tenant and is
// rejected 401 in that already-Approved chunk's current, shipped state - a defect in that chunk,
// not something this chunk may fix by editing ApprovalsHitl's own files. This host stands up the
// exact same real endpoint/application/persistence code, with a test-only claims-setting
// middleware ahead of UseTenantResolution (the same class of stand-in
// HumanApprovalNodeExecutor.cs's own header already names as this chunk's disclosed workaround),
// so this chunk's own real HttpApprovalTaskServiceClient can be exercised for real, end to end,
// over a genuine TCP connection a separately-started, hard-killable Worker process can also reach.
//
// Also overrides IWorkflowEventPublisher with this chunk's own real DurableTaskWorkflowEventPublisher
// (AddApprovalsHitl's own default is InMemoryWorkflowEventPublisher, which nothing outside its own
// process could ever observe) - pointed at the SAME real SQL-backed DTF task hub the replay test's
// Worker process runs against, so a human "approving" a task through this host raises a REAL DTF
// external event against the REAL, separately-hosted orchestration instance, exactly like
// production ApprovalsHitl would once wired to use this class (see that class's own header).

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Net.Http.Json;
using System.Security.Claims;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.ApprovalsHitl.Api.Auth;
using AgentPlatform.ApprovalsHitl.Api.Contracts;
using AgentPlatform.ApprovalsHitl.Api.Endpoints;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Infrastructure.DependencyInjection;
using AgentPlatform.IdentityAccess.Infrastructure.DependencyInjection;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.ProjectsService.Infrastructure.DependencyInjection;
using AgentPlatform.PlatformApi.Security.Authentication;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.PlatformApi.Security.Principals;

using DurableTask.Core;
using DurableTask.SqlServer;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Owns one real, running, in-process ApprovalsHitl host for a single test's/test class's own tenant.</summary>
public sealed class ApprovalsHitlTestHost : IAsyncDisposable
{
    private WebApplication? _app;
    private int _cancelForRunHeld;
    private int _cancelForRunServed;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _warnings = new();

    /// <summary>Warning and error log lines this host emitted (for example a rejected token), kept so a failing test can show why a request was refused.</summary>
    public IReadOnlyCollection<string> Warnings => _warnings.ToArray();

    /// <summary>
    /// When true, the FIRST <c>cancel-for-run</c> request is held open (never answered, never executed) until its caller
    /// disconnects - used to kill the Worker while its cleanup activity is mid-call. Later requests go through normally.
    /// </summary>
    public bool HoldFirstCancelForRun { get; set; }

    /// <summary>Completed when the first <c>cancel-for-run</c> request reaches this host (i.e. the cleanup activity has started).</summary>
    public TaskCompletionSource CancelForRunArrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How many <c>cancel-for-run</c> requests were actually executed and answered successfully.</summary>
    public int CancelForRunServed => Volatile.Read(ref _cancelForRunServed);

    /// <summary>The base address this test run's Worker process (or direct HttpClient) should point <c>PlatformApiBaseAddress</c> at.</summary>
    public string BaseAddress { get; }

    /// <summary>The single tenant every request against this host is unconditionally attributed to.</summary>
    public Guid TenantId { get; }

    /// <summary>Creates the host shell with its fixed listen address/tenant - internal state only; <see cref="StartAsync"/> does the actual composition and listening.</summary>
    /// <param name="port">The dedicated TCP port this host listens on.</param>
    /// <param name="tenantId">The single tenant every request against this host is unconditionally attributed to.</param>
    private ApprovalsHitlTestHost(int port, Guid tenantId)
    {
        BaseAddress = $"http://localhost:{port}";
        TenantId = tenantId;
    }

    /// <summary>
    /// Builds and starts a real Kestrel host on <paramref name="port"/>, composing ApprovalsHitl's
    /// real Application/Infrastructure/Api.Endpoints code around a fixed ambient tenant and a real
    /// <see cref="DurableTaskWorkflowEventPublisher"/> pointed at <paramref name="taskHubName"/>.
    /// </summary>
    /// <param name="port">The dedicated TCP port to bind Kestrel to.</param>
    /// <param name="tenantId">The single tenant this host's test-only claims middleware attributes every request to.</param>
    /// <param name="taskHubName">The real DTF task hub name the overridden IWorkflowEventPublisher raises events against - must match the test's own dispatched orchestration's task hub.</param>
    /// <remarks>
    /// Steps:
    /// 1. Build a WebApplication with no launch profile/appsettings dependency - every setting
    ///    this component needs is supplied via in-memory configuration or defaults.
    /// 2. Register the real AddMultiTenancy/AddApprovalsHitl services, then override
    ///    IWorkflowEventPublisher with the real DurableTaskWorkflowEventPublisher (see this file's
    ///    own header for why the library's own in-memory default is unobservable across processes).
    /// 3. Insert the test-only claims-setting middleware immediately before UseTenantResolution -
    ///    this is the ONLY departure from ApprovalsHitl.Api's own real Program.cs, and it exists
    ///    entirely in this test project, never in ApprovalsHitl's own source.
    /// 4. Map the real ApprovalTaskEndpoints and start listening.
    /// </remarks>
    public static async Task<ApprovalsHitlTestHost> StartAsync(int port, Guid tenantId, string taskHubName)
    {
        var host = new ApprovalsHitlTestHost(port, tenantId);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseUrls(host.BaseAddress);
        builder.Logging.ClearProviders();
        builder.Logging.AddDebug();
        builder.Logging.AddProvider(new WarningCaptureProvider(host._warnings));

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:ApprovalsHitl"] = SqlTestSupport.ConnectionString,
                ["ConnectionStrings:Tenancy"] = SqlTestSupport.ConnectionString,
                ["Jwt:Issuer"] = UserIssuer,
                ["Jwt:Audience"] = UserAudience,
                ["Jwt:SigningKeyBase64"] = UserKeyBase64,
                ["ServiceAuth:Issuer"] = "agentplatform-agent-runner",
                ["ServiceAuth:Audience"] = "agentplatform-platform-api-internal",
                // The PUBLIC half of the per-run generated key the real Worker process signs with (see ServiceTestKeys).
                ["ServiceAuth:PublicKeyPem"] = ServiceTestKeys.GeneratedPublicPem,
            })
            .Build();

        builder.Services.AddMultiTenancy(SqlTestSupport.ConnectionString);
        builder.Services.AddApprovalsHitl(configuration);
        builder.Services.AddIdentityAccess(SqlTestSupport.ConnectionString);

        // The real project-access wiring, as the merged PlatformApi host composes it: AddApprovalsHitl alone leaves the
        // fail-closed NoProjectAccess default (no administrator, empty project scope), under which no resolver - Admin
        // included - could ever resolve a task. The persona-backed permission checker feeds the one shared policy.
        builder.Services.AddScoped<AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker, AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection.ProjectsPermissionCheckerAdapter>();
        builder.Services.AddProjectAccessPolicy(SqlTestSupport.ConnectionString);
        builder.Services.AddApprovalsApi();
        builder.Services.AddPlatformAuthentication(configuration);
        builder.Services.AddCallerPrincipals();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, CallerPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, CallerAuthorizationHandler>();

        // Real DTF client, pointed at the same SQL-backed task hub the replay test's Worker uses -
        // overrides AddApprovalsHitl's own InMemoryWorkflowEventPublisher default (see this file's header).
        builder.Services.AddSingleton(sp =>
        {
            var settings = new SqlOrchestrationServiceSettings(SqlTestSupport.ConnectionString, taskHubName, SqlTestSupport.DtfSchemaFor(taskHubName));
            return new SqlOrchestrationService(settings);
        });
        builder.Services.AddSingleton<IOrchestrationServiceClient>(sp => sp.GetRequiredService<SqlOrchestrationService>());
        builder.Services.AddSingleton(sp => new TaskHubClient(sp.GetRequiredService<IOrchestrationServiceClient>()));
        builder.Services.AddSingleton<IWorkflowEventPublisher, DurableTaskWorkflowEventPublisher>();

        var app = builder.Build();
        host._app = app;

        // The real Approvals auth pipeline (user + service JWT validation, then tenant resolution, then
        // authorization), in the same order as the Api's own Program.cs - no injected principal.
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.Value!.EndsWith("/cancel-for-run", StringComparison.Ordinal))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            host.CancelForRunArrived.TrySetResult();
            if (host.HoldFirstCancelForRun && Interlocked.Increment(ref host._cancelForRunHeld) == 1)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The caller (the killed Worker) went away; the held request is dropped unexecuted.
                }

                return;
            }

            await next(context).ConfigureAwait(false);
            if (context.Response.StatusCode is >= 200 and < 300)
            {
                Interlocked.Increment(ref host._cancelForRunServed);
            }
        });

        app.UseAuthentication();
        app.UseTenantResolution();
        app.UseCallerPrincipals();
        app.UseAuthorization();
        app.MapApprovalTaskEndpoints();

        await app.StartAsync().ConfigureAwait(false);
        return host;
    }

    /// <summary>
    /// Resolves a pending task over a real HTTP call to this host's own
    /// <c>POST /api/v1/approval-tasks/{id}/resolve</c> endpoint - the same request path a real,
    /// authorized human's browser session would take, real tenant-filtered persistence and real
    /// authorization check included. Raises a real DTF external event via this host's own
    /// <see cref="DurableTaskWorkflowEventPublisher"/> override on success.
    /// </summary>
    /// <param name="taskId">The task to resolve.</param>
    /// <param name="decisionCode">"Approved" or "Rejected".</param>
    /// <param name="resolverUserId">A user this host's own seeded data has already granted resolve authorization to (e.g. via the override role).</param>
    public async Task ResolveTaskAsync(Guid taskId, string decisionCode, Guid resolverUserId)
    {
        using var client = new HttpClient { BaseAddress = new Uri(BaseAddress) };
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", MintUserToken(resolverUserId));
        var response = await client.PostAsJsonAsync(
            $"/api/v1/approval-tasks/{taskId}/resolve",
            new ResolveApprovalTaskContract(decisionCode, "Resolved by AgentPlatform.AgentRunner.Tests")).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private const string UserIssuer = "https://webapi-gateway.local.agentplatform";
    private const string UserAudience = "agentplatform-console";

    // Fixed, publicly-visible, test-only user key (never a real secret). The service side is asymmetric: this host holds only the PUBLIC
    // half of the dev key pair the Runner Worker process loads from its appsettings.Development.json, so the real Worker's tokens validate here.
    private const string UserKeyBase64 = "dGVzdC11c2VyLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAwMQ==";

    /// <summary>Mints the same shape of user token the Gateway issues, signed with this host's user-token key.</summary>
    private string MintUserToken(Guid userId)
    {
        var key = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(Convert.FromBase64String(UserKeyBase64));
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            UserIssuer,
            UserAudience,
            new[] { new Claim("sub", userId.ToString()), new Claim("tenant_id", TenantId.ToString()) },
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new Microsoft.IdentityModel.Tokens.SigningCredentials(key, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.HmacSha256));
        return new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Stops the real Kestrel host.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync().ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>A logger provider that keeps Warning-and-above messages in a queue, so a failing test can report why the host refused a request.</summary>
internal sealed class WarningCaptureProvider : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _sink;

    /// <summary>Creates the provider over the queue it appends to.</summary>
    /// <param name="sink">Receives one line per Warning-or-higher message.</param>
    public WarningCaptureProvider(System.Collections.Concurrent.ConcurrentQueue<string> sink) => _sink = sink;

    /// <summary>Creates a logger for a category.</summary>
    /// <param name="categoryName">The logging category.</param>
    /// <returns>A logger that appends to the queue.</returns>
    public ILogger CreateLogger(string categoryName) => new Capture(categoryName, _sink);

    /// <summary>Nothing to release.</summary>
    public void Dispose()
    {
    }

    private sealed class Capture : ILogger
    {
        private readonly string _category;
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _sink;

        /// <summary>Creates a logger that queues warnings and errors of one category.</summary>
        public Capture(string category, System.Collections.Concurrent.ConcurrentQueue<string> sink)
        {
            _category = category;
            _sink = sink;
        }

        /// <inheritdoc/>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                _sink.Enqueue($"{logLevel} {_category}: {formatter(state, exception)} {exception}");
            }
        }
    }
}
