// File: AuditExportHttpTests.cs
// HTTP tests of the audit read API changes of build-platform-audit (threat note T6 and T7) over the real Platform API host and the real audit store:
//   CC-F08  a tenant Admin's JSON page and CSV export contain none of the called-side field names (CalledMachine, CalledProcessId, CalledService,
//           CalledServiceVersion, CalledEndpoint) nor TokenId, and none of their seeded values; the caller identity, IP and user agent are present.
//   T7      the export is tenant-bound (another tenant's rows never appear), neutralizes formula-leading cells, states its row cap in a header,
//           truncates beyond it (proven on a host whose cap is lowered to 50; the production cap stays 10,000, QA-10), and is itself audited
//           (audit.exported with the row count).
//   Filters projectId and principalType narrow the list.
// Queue step 16: every test holds the fixed Test Settings tenant and Test Isolation (the other tenant) through HeldTenants (InitializeAsync and DisposeAsync): the tests write audit rows into both tenants and
// export them per tenant, always narrowed by a unique client marker (the audit trail is append-only and keeps every earlier test's rows).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.Audit.Api;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The audit list and export over HTTP; see this file's header.</summary>
public sealed class AuditExportHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] HiddenFieldNames = { "calledMachine", "CalledMachine", "calledProcessId", "CalledProcessId", "calledService", "CalledService", "calledEndpoint", "CalledEndpoint", "tokenId", "TokenId", "callerHostReported", "CallerHostReported" };

    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;
    private PersonaTenant _other = null!;

    /// <summary>Creates the class over the real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public AuditExportHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Holds the fixed Test Settings tenant and Test Isolation (the other tenant).</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync(withOther: true);
        _tenant = _held.Tenant;
        _other = _held.Other!;
    }

    /// <summary>Releases the held tenants (the audit rows stay, append-only; every read is scoped by a unique marker).</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    private Task AppendAsync(Guid tenant, string clientId, string? userAgent = null, string machine = "PLATFORM-HOST-7", string tokenId = "jti-0001", Guid? project = null, AuditPrincipalType kind = AuditPrincipalType.Service) =>
        _factory.Services.GetRequiredService<IAuditWriter>().AppendAsync(new AuditEvent
        {
            Category = "audit",
            EventType = "audit.read",
            TenantId = tenant,
            ProjectId = project,
            Caller = new AuditCallerContext
            {
                PrincipalType = kind,
                ClientId = clientId,
                TenantId = tenant,
                TokenId = tokenId,
                CallerIp = "198.51.100.9",
                UserAgent = userAgent ?? "agent/1.0",
                CallerHostReported = "runner-box-3",
                CalledMachine = machine,
                CalledProcessId = 4242,
                CalledService = "platform-api-internal-svc",
                CalledServiceVersion = "9.9.9-internal",
                CalledEndpoint = "http://10.0.0.5:5000/internal/topology",
            },
            Attributes = new Dictionary<string, object?> { ["returned"] = 1 },
        });

    /// <summary>CC-F08: the tenant Admin's JSON and CSV never contain the called side, the token id or the reported caller host (names or values); identity, IP and user agent remain.</summary>
    [Fact]
    public async Task TenantAdmin_NeverSees_TheCalledSide_OrTheTokenId()
    {
        var marker = "ccf08-" + Guid.NewGuid().ToString("N")[..12];
        var machine = "SECRET-MACHINE-" + Guid.NewGuid().ToString("N")[..8];
        await AppendAsync(_tenant.TenantId, marker, machine: machine, tokenId: "jti-" + marker);

        using var client = await _tenant.ClientAsync(_factory, "Admin");
        var json = await client.GetStringAsync("/api/v1/audit/events?clientId=" + marker);
        var csv = await client.GetStringAsync("/api/v1/audit/events/export?clientId=" + marker);

        foreach (var body in new[] { json, csv })
        {
            Assert.DoesNotContain(machine, body, StringComparison.Ordinal);
            Assert.DoesNotContain("jti-" + marker, body, StringComparison.Ordinal);
            Assert.DoesNotContain("platform-api-internal-svc", body, StringComparison.Ordinal);
            Assert.DoesNotContain("9.9.9-internal", body, StringComparison.Ordinal);
            Assert.DoesNotContain("internal/topology", body, StringComparison.Ordinal);
            Assert.All(HiddenFieldNames, name => Assert.DoesNotContain(name, body, StringComparison.Ordinal));
            Assert.Contains(marker, body, StringComparison.Ordinal);
            Assert.Contains("198.51.100.9", body, StringComparison.Ordinal);
            Assert.Contains("agent/1.0", body, StringComparison.Ordinal);
            Assert.DoesNotContain("runner-box-3", body, StringComparison.Ordinal); // owner 2026-11-20: the reported caller host is hidden from tenant Admins
        }
    }

    /// <summary>T7: the export is tenant-bound, neutralizes formula cells, states the cap and is itself audited with the row count.</summary>
    [Fact]
    public async Task Export_IsTenantBound_NeutralizesFormulas_AndIsAudited()
    {
        var marker = "csv-" + Guid.NewGuid().ToString("N")[..12];
        await AppendAsync(_tenant.TenantId, marker, userAgent: "=HYPERLINK(\"http://evil\",\"x\")");
        await AppendAsync(_tenant.TenantId, marker, userAgent: "+cmd|' /C calc'!A0");
        await AppendAsync(_other.TenantId, marker, userAgent: "other-tenant-agent");

        using var client = await _tenant.ClientAsync(_factory, "Admin");
        var reader = "export-reader/" + Guid.NewGuid().ToString("N");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", reader);
        using var response = await client.GetAsync("/api/v1/audit/events/export?clientId=" + marker);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(AuditEventsController.ExportRowCap.ToString(System.Globalization.CultureInfo.InvariantCulture), response.Headers.GetValues("X-Audit-Row-Cap").Single());
        Assert.Equal("false", response.Headers.GetValues("X-Audit-Truncated").Single());
        var csv = await response.Content.ReadAsStringAsync();
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\",\"\"x\"\")\"", csv, StringComparison.Ordinal);
        Assert.Contains("\"'+cmd|' /C calc'!A0\"", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("other-tenant-agent", csv, StringComparison.Ordinal);
        Assert.DoesNotContain(_other.TenantId.ToString(), csv, StringComparison.OrdinalIgnoreCase);

        var row = Assert.Single(await AuditRows.ByUserAgentAsync(reader), r => r.EventType == "audit.exported");
        Assert.Equal("Granted", row.Outcome);
        Assert.Equal("Admin", row.PersonaAtTime);
        Assert.Contains("\"returned\":2", row.Attributes, StringComparison.Ordinal);
        Assert.Contains("\"truncated\":false", row.Attributes, StringComparison.Ordinal);
    }

    /// <summary>T7 cap (QA-10): on a host whose cap is lowered to 50, 51 matching rows export exactly 50 and say so; the production cap stays 10,000.</summary>
    [Fact]
    public async Task Export_IsCapped_AndSaysSo()
    {
        Assert.Equal(10_000, AuditEventsController.ExportRowCap);
        Assert.Equal(10_000, new AuditOptions().ExportRowCap);
        Assert.Equal(10_000, _factory.Services.GetRequiredService<AuditOptions>().ExportRowCap);

        const int cap = 50;
        await using var capped = _factory.WithWebHostBuilder(b => Microsoft.AspNetCore.TestHost.WebHostBuilderExtensions.ConfigureTestServices(b, s => AuditTestHost.Tune(s, o => o.ExportRowCap = cap)));
        var marker = "cap-" + Guid.NewGuid().ToString("N")[..12];
        var writer = capped.Services.GetRequiredService<IAuditWriter>();
        for (var i = 0; i < cap + 1; i++)
        {
            await writer.AppendAsync(new AuditEvent
            {
                Category = "audit",
                EventType = "audit.read",
                TenantId = _tenant.TenantId,
                Caller = new AuditCallerContext { PrincipalType = AuditPrincipalType.Service, ClientId = marker, TenantId = _tenant.TenantId },
                Attributes = new Dictionary<string, object?> { ["returned"] = i },
            });
        }

        using var client = await _tenant.ClientAsync(capped, "Admin");
        using var response = await client.GetAsync("/api/v1/audit/events/export?clientId=" + marker);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(cap.ToString(System.Globalization.CultureInfo.InvariantCulture), response.Headers.GetValues("X-Audit-Row-Cap").Single());
        Assert.Equal("true", response.Headers.GetValues("X-Audit-Truncated").Single());
        var lines = (await response.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(cap + 1, lines.Length);
    }

    /// <summary>The projectId and principalType filters narrow the list; a bad principal type is 400.</summary>
    [Fact]
    public async Task ProjectAndPrincipalTypeFilters_Narrow_TheList()
    {
        var marker = "pf-" + Guid.NewGuid().ToString("N")[..12];
        var project = Guid.NewGuid();
        await AppendAsync(_tenant.TenantId, marker, project: project);
        await AppendAsync(_tenant.TenantId, marker);
        await AppendAsync(_tenant.TenantId, marker, kind: AuditPrincipalType.User);

        using var client = await _tenant.ClientAsync(_factory, "Admin");
        async Task<int> Count(string q) => (await client.GetFromJsonAsync<JsonElement>($"/api/v1/audit/events?clientId={marker}&{q}")).GetProperty("items").GetArrayLength();
        Assert.Equal(1, await Count("projectId=" + project));
        Assert.Equal(2, await Count("principalType=Service"));
        Assert.Equal(1, await Count("principalType=user"));
        using var bad = await client.GetAsync("/api/v1/audit/events?principalType=Root");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    /// <summary>The CSV cell rule on its own: quotes doubled, every formula-leading character neutralized.</summary>
    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("\tx", "\"'\tx\"")]
    [InlineData("\rx", "\"'\rx\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("plain", "\"plain\"")]
    public void Cell_QuotesAndNeutralizes(string raw, string expected) => Assert.Equal(expected, AuditEventsController.Cell(raw));
}
