// File: PlatformAuditArchitectureTests.cs
// The architecture test of build-platform-audit (threat note docs/architecture/threat-models/platform-audit.md, T1). It reads the REAL Platform API host's
// EndpointDataSource (Gateway controllers, Registry and Approvals minimal APIs, the audit read API) and fails when:
//   - a POST, PUT, PATCH, DELETE (or method-less) endpoint carries neither [Audited] nor [NotAudited] (with a non-empty reason);
//   - a listed security-sensitive GET (secret health, artifact download, audit export, LLM key views) is not [Audited];
//   - an [Audited] event type is not registered in the host's audit catalog;
//   - the [NotAudited] set differs from the reviewed list below, in either direction.
// A negative test runs the same checker over a small host with a deliberately unmarked POST and proves it is reported.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Finds endpoints that break the audit declaration rule.</summary>
public static class AuditCoverage
{
    /// <summary>The GET routes that must be audited (reads of secrets, artifacts, secret health, the audit export, LLM key views).</summary>
    public static readonly string[] SensitiveGets =
    {
        "GET api/v1/admin/secret-health",
        "GET api/v1/artifacts/{}/content",
        "GET api/v1/audit/events/export",
        "GET api/v1/llm/provider-keys",
        "GET api/v1/projects/{}/llm/provider-keys",
    };

    /// <summary>Method-less endpoints that need no declaration, with the reason.</summary>
    public static readonly Dictionary<string, string> Exempt = new()
    {
        ["ANY health"] = "Health check: reads dependency status only, changes nothing.",
    };

    /// <summary>Lists the violations of a set of endpoints.</summary>
    /// <param name="services">The host's services (EndpointDataSource).</param>
    /// <param name="catalog">The audit catalog, or null to skip the registration check.</param>
    /// <returns>One line per violation.</returns>
    public static List<string> Violations(IServiceProvider services, AuditEventTypeCatalog? catalog)
    {
        var violations = new List<string>();
        foreach (var endpoint in services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? new List<string>();
            var template = endpoint.RoutePattern.RawText ?? string.Empty;
            var audited = endpoint.Metadata.GetMetadata<IAuditedEndpointMetadata>();
            var notAudited = endpoint.Metadata.GetMetadata<INotAuditedEndpointMetadata>();
            foreach (var method in methods.Count == 0 ? new[] { "ANY" } : methods.ToArray())
            {
                var key = PlatformRoutes.Normalize(method, template);
                var mutating = method is "POST" or "PUT" or "PATCH" or "DELETE" or "ANY";
                if (mutating && !Exempt.ContainsKey(key) && audited is null && string.IsNullOrWhiteSpace(notAudited?.Reason))
                {
                    violations.Add($"{key}: neither [Audited] nor [NotAudited(reason)]");
                }

                if (SensitiveGets.Contains(key) && audited is null)
                {
                    violations.Add($"{key}: a sensitive GET must be [Audited]");
                }

                if (audited is not null && catalog is not null && catalog.Find(audited.EventType) is null)
                {
                    violations.Add($"{key}: event type '{audited.EventType}' is not registered");
                }

                if (audited is not null && notAudited is not null)
                {
                    violations.Add($"{key}: both [Audited] and [NotAudited]");
                }
            }
        }

        return violations;
    }

    /// <summary>Lists the [NotAudited] endpoints of a host.</summary>
    /// <param name="services">The host's services.</param>
    /// <returns>Keys.</returns>
    public static List<string> NotAudited(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<INotAuditedEndpointMetadata>() is not null)
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? new List<string> { "ANY" }).Select(m => PlatformRoutes.Normalize(m, e.RoutePattern.RawText ?? string.Empty)))
            .Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
}

/// <summary>The audit architecture test over the real host; see this file's header.</summary>
public sealed class PlatformAuditArchitectureTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    /// <summary>The reviewed [NotAudited] endpoints (each carries its reason in code).</summary>
    private static readonly string[] ReviewedNotAudited =
    {
        "DELETE api/v1/workflow-studio/comments/{}",
        "POST api/v1/connector-definitions/import/preview",
        "POST api/v1/workflow-studio/chat",
        "POST api/v1/workflow-studio/workflows/{}/comments",
        "PUT api/v1/workflow-studio/comments/{}",
        "PUT api/v1/workflow-studio/comments/{}/resolution",
        "PUT api/v1/workflow-studio/layouts/{}",
    };

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public PlatformAuditArchitectureTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Every mutating endpoint declares its audit, every sensitive GET is audited, every declared type is registered.</summary>
    [Fact]
    public void EveryMutatingEndpoint_DeclaresItsAudit_AndEveryDeclaredTypeIsRegistered()
    {
        var violations = AuditCoverage.Violations(_factory.Services, _factory.Services.GetRequiredService<AuditEventTypeCatalog>());
        Assert.True(violations.Count == 0, "Audit declaration violations:\n" + string.Join("\n", violations));
    }

    /// <summary>The [NotAudited] set equals the reviewed list exactly (a new exception needs a review; a stale one cannot linger).</summary>
    [Fact]
    public void NotAuditedEndpoints_EqualTheReviewedList()
    {
        Assert.Equal(ReviewedNotAudited.OrderBy(k => k, StringComparer.Ordinal).ToList(), AuditCoverage.NotAudited(_factory.Services));
    }

    /// <summary>The sensitive GET list is not stale: each of its routes really exists in the host.</summary>
    [Fact]
    public void SensitiveGets_AllExist()
    {
        var keys = PlatformRoutes.Describe(_factory.Services).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        Assert.All(AuditCoverage.SensitiveGets, k => Assert.Contains(k, keys));
    }

    /// <summary>Negative test: the checker reports a deliberately unmarked POST and an audited GET with an unregistered type, and accepts the marked ones.</summary>
    [Fact]
    public async Task Checker_Reports_AnUnmarkedEndpoint()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting();
        await using var app = builder.Build();
        app.MapPost("/probe/unmarked", () => Results.Ok());
        app.MapPost("/probe/marked", () => Results.Ok()).WithMetadata(new AuditedAttribute("audit.read"));
        app.MapPost("/probe/exempted", () => Results.Ok()).NotAudited("probe");
        app.MapGet("/probe/unregistered", () => Results.Ok()).WithMetadata(new AuditedAttribute("probe.never.registered"));
        await app.StartAsync();

        var catalog = new AuditEventTypeCatalog();
        catalog.Register(AuditEventTypeDefinition.Of("audit.read", "audit"));
        var violations = AuditCoverage.Violations(app.Services, catalog);

        Assert.Contains(violations, v => v.StartsWith("POST probe/unmarked", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.StartsWith("GET probe/unregistered", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains("probe/marked", StringComparison.Ordinal));
        Assert.DoesNotContain(violations, v => v.Contains("probe/exempted", StringComparison.Ordinal));
        await app.StopAsync();
    }
}
