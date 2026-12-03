// File: ApprovalSettingsHttpTests.cs
// HTTP behaviour of build-simple-approvals' tenant setting "Require a second person", against the real Platform API host, real JWT validation, the real permission handler and real SQL personas:
//   * GET and PUT /api/v1/tenant/approval-settings: the default is ON for a tenant; only a tenant Admin can change it (Project Owner, Author, Approver and Viewer get 403 and nothing is stored);
//     everyone who can view the catalog can READ the flag, and only an Admin also sees who changed it and when;
//   * every change is audited BEFORE it is stored (identity.approval-settings.updated, Required; the new value as a flag): a failed audit write is a 503 and the stored value stays, and a refused attempt is audited Denied;
//   * a maker who approves their own item (setting off) over HTTP gets the selfApproved flag on that audit event, and a second person's approval never does (SelfApprovalAuditMarker);
//   * the tenant always comes from the token (a body or query tenant is ignored).
// Every test holds the fixed Test Settings tenant (HeldTenants) because the setting is whole-tenant state; each restores ON in a finally (the hold's reset also removes the row, which means ON).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>HTTP behaviour of the tenant approval setting; see the file header.</summary>
public sealed class ApprovalSettingsHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Platform API host.</param>
    public ApprovalSettingsHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Reads a response body as JSON.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>The audit event type of a change to the setting.</summary>
    private const string SettingEvent = "identity.approval-settings.updated";

    /// <summary>A fresh User-Agent value, so a test finds exactly its own audit rows (the audit table is append-only and shared).</summary>
    private static string Marker() => "approval-settings-test/" + Guid.NewGuid().ToString("N");

    /// <summary>Builds a client for a persona of the held tenant whose requests all carry <paramref name="marker"/> as User-Agent.</summary>
    /// <param name="factory">The host to talk to.</param>
    /// <param name="tenant">The held tenant.</param>
    /// <param name="persona">The persona label.</param>
    /// <param name="marker">The audit marker.</param>
    /// <returns>The client.</returns>
    private static async Task<HttpClient> MarkedClientAsync(WebApplicationFactory<Program> factory, PersonaTenant tenant, string persona, string marker)
    {
        var client = await tenant.ClientAsync(factory, persona);
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", marker);
        return client;
    }

    /// <summary>Reads the stored flag through GET as an Admin.</summary>
    private static async Task<bool> ReadFlagAsync(HttpClient admin) =>
        (await JsonAsync(await admin.GetAsync("/api/v1/tenant/approval-settings"))).GetProperty("requireSecondPerson").GetBoolean();

    /// <summary>With nothing stored the setting reads ON; an Admin turns it off (stored with who and when), reads it back, and turns it on again.</summary>
    [Fact]
    public async Task Setting_DefaultsOn_AdminChangesIt_AndItIsAudited()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        var marker = Marker();
        using var admin = await MarkedClientAsync(_factory, tenant, "Admin", marker);
        try
        {
            var before = await JsonAsync(await admin.GetAsync("/api/v1/tenant/approval-settings"));
            Assert.True(before.GetProperty("requireSecondPerson").GetBoolean());
            Assert.True(before.GetProperty("canChange").GetBoolean());

            var put = await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false });
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);

            var after = await JsonAsync(await admin.GetAsync("/api/v1/tenant/approval-settings"));
            Assert.False(after.GetProperty("requireSecondPerson").GetBoolean());
            Assert.Equal(tenant.Users["Admin"], after.GetProperty("updatedByUserId").GetGuid());
            Assert.Equal(JsonValueKind.String, after.GetProperty("updatedAt").ValueKind);
        }
        finally
        {
            var restore = await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = true });
            Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        }

        Assert.True(await ReadFlagAsync(admin));

        // Exactly two Granted records carry this test's marker: the change to false and the restore to true, each by the Admin, in this tenant, in that order.
        var rows = (await AuditRows.WaitAsync(marker, r => r.Count(x => x.EventType == SettingEvent) >= 2)).Where(r => r.EventType == SettingEvent).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(("Granted", tenant.TenantId, tenant.Users["Admin"]), (r.Outcome, r.TenantId, r.UserId)));
        Assert.Equal(new[] { false, true }, rows.Select(r => JsonDocument.Parse(r.Attributes).RootElement.GetProperty("requireSecondPerson").GetBoolean()).ToArray());
    }

    /// <summary>Roles that hold agents.manage but are not tenant administrators, and a Viewer, cannot change it: 403, nothing stored, a Denied record.</summary>
    [Theory]
    [InlineData("Project Owner")]
    [InlineData("Author")]
    [InlineData("Approver")]
    [InlineData("Viewer")]
    public async Task Setting_NonAdministrators_CannotChangeIt(string persona)
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        var marker = Marker();
        using var client = await MarkedClientAsync(_factory, tenant, persona, marker);
        using var admin = await tenant.ClientAsync(_factory, "Admin");

        var response = await client.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantApprovalSettings WHERE TenantId = @T AND RequireSecondPerson = 0", ("@T", tenant.TenantId)));
        Assert.True(await ReadFlagAsync(admin));
        // The refusal is audited Denied with this caller's identity and never as a change. A persona without agents.manage (Approver, Viewer) is stopped by the permission policy before the endpoint, which
        // writes the platform's access.authorization.denied row (PermissionMissing); a persona with agents.manage (Project Owner, Author) reaches the controller, whose 403 is the setting's own event, Denied.
        var expected = persona is "Approver" or "Viewer" ? RequestAuditEventTypes.AuthorizationDenied : SettingEvent;
        var all = await AuditRows.WaitAsync(marker, r => r.Any(x => x.EventType == expected));
        var denied = Assert.Single(all.Where(r => r.EventType == expected));
        Assert.Equal(("Denied", tenant.TenantId, tenant.Users[persona]), (denied.Outcome, denied.TenantId, denied.UserId));
        if (expected != SettingEvent)
        {
            Assert.Equal("PermissionMissing", denied.ReasonCode);
        }

        Assert.DoesNotContain(all, r => r.EventType == SettingEvent && r.Outcome == "Granted");
    }

    /// <summary>A failed audit write on PUT is a 503 (the change is Required-audited, recorded before it is stored) and the stored value stays as it was; GET still shows ON.</summary>
    /// <remarks>Steps: 1. Replace the audit store with one that fails Granted appends of the setting's event. 2. PUT false as an Admin: 503. 3. GET shows true and no row says false. 4. The normal host still changes it.</remarks>
    [Fact]
    public async Task Setting_FailedAuditWrite_Is503_AndTheValueIsUnchanged()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new SelectivelyFailingAuditStore(ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), new[] { SettingEvent }, grantedOnly: true)))));
        using var failingAdmin = await tenant.ClientAsync(failing, "Admin");
        using var admin = await tenant.ClientAsync(_factory, "Admin");

        var put = await failingAdmin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, put.StatusCode);
        Assert.True(await ReadFlagAsync(failingAdmin));
        Assert.True(await ReadFlagAsync(admin));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantApprovalSettings WHERE TenantId = @T AND RequireSecondPerson = 0", ("@T", tenant.TenantId)));
    }

    /// <summary>
    /// With the setting off, a maker who publishes their own writing tool over HTTP gets the selfApproved flag on that publish event; a second person publishing someone else's tool never does,
    /// and with the setting ON the same self-publish is refused and carries no flag.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. As the Admin create two writing tools with drafts. The Admin turns the setting off.
    /// 2. The Admin publishes the first tool (own item): 204, and the audit row of that publish carries selfApproved.
    /// 3. An Approver publishes the second tool (Admin's item): 204, and its row has no selfApproved.
    /// 4. The setting is restored ON in a finally.
    /// </remarks>
    [Fact]
    public async Task SelfApproval_IsMarkedOnTheAuditEvent_ButASecondPersonsApprovalIsNot()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        var selfMarker = Marker();
        var otherMarker = Marker();
        using var admin = await MarkedClientAsync(_factory, tenant, "Admin", selfMarker);
        using var approver = await MarkedClientAsync(_factory, tenant, "Approver", otherMarker);
        var own = await NewWritingToolDraftAsync(admin);
        var theirs = await NewWritingToolDraftAsync(admin);
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false })).StatusCode);

            Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(admin, own)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(approver, theirs)).StatusCode);
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = true });
        }

        var selfRows = (await AuditRows.WaitAsync(selfMarker, r => r.Any(x => x.EventType == "catalog.tool.published"))).Where(r => r.EventType == "catalog.tool.published").ToList();
        var selfRow = Assert.Single(selfRows);
        Assert.Equal("Granted", selfRow.Outcome);
        Assert.True(JsonDocument.Parse(selfRow.Attributes).RootElement.GetProperty("selfApproved").GetBoolean());
        var otherRow = Assert.Single((await AuditRows.WaitAsync(otherMarker, r => r.Any(x => x.EventType == "catalog.tool.published"))).Where(r => r.EventType == "catalog.tool.published").ToList());
        Assert.Equal("Granted", otherRow.Outcome);
        Assert.False(JsonDocument.Parse(otherRow.Attributes).RootElement.TryGetProperty("selfApproved", out _));

        // Setting ON again: the maker's own publish is refused and carries no mark.
        var refusedMarker = Marker();
        using var again = await MarkedClientAsync(_factory, tenant, "Admin", refusedMarker);
        var third = await NewWritingToolDraftAsync(again);
        Assert.Equal(HttpStatusCode.Conflict, (await PublishAsync(again, third)).StatusCode); // the maker-checker refusal of a tool publish is 409
        Assert.DoesNotContain(await AuditRows.ByUserAgentAsync(refusedMarker), r => r.EventType == "catalog.tool.published" && r.Outcome == "Granted");
    }

    /// <summary>Creates a writing tool with a draft version as the caller and returns the version id.</summary>
    private static async Task<Guid> NewWritingToolDraftAsync(HttpClient client)
    {
        var tool = await client.PostAsJsonAsync("/api/v1/tools", new { name = FixedTestData.UniqueName("t"), description = "d" });
        Assert.Equal(HttpStatusCode.Created, tool.StatusCode);
        var toolId = (await JsonAsync(tool)).GetProperty("toolId").GetGuid();
        var draft = await client.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{\"url\":\"https://example.test\"}", inputSchemaJson = "{\"type\":\"object\"}", sideEffect = "Write"
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        return (await JsonAsync(draft)).GetProperty("toolVersionId").GetGuid();
    }

    /// <summary>Publishes a tool version with the version's current ETag.</summary>
    private static async Task<HttpResponseMessage> PublishAsync(HttpClient client, Guid versionId)
    {
        var read = await client.GetAsync($"/api/v1/tools/versions/{versionId}");
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tools/versions/{versionId}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag!.Tag);
        return await client.SendAsync(publish);
    }

    /// <summary>A caller who can view the catalog reads the flag but not who changed it; the flag says they cannot change it.</summary>
    [Fact]
    public async Task Setting_CanBeReadByAViewer_WithoutWhoChangedIt()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false })).StatusCode);

            var seen = await JsonAsync(await viewer.GetAsync("/api/v1/tenant/approval-settings"));

            Assert.False(seen.GetProperty("requireSecondPerson").GetBoolean());
            Assert.False(seen.GetProperty("canChange").GetBoolean());
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("updatedByUserId").ValueKind);
            Assert.Equal(JsonValueKind.Null, seen.GetProperty("updatedAt").ValueKind);
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = true });
        }
    }

    /// <summary>The tenant is always the token's: a tenant id in the body or query is ignored and another tenant's setting is untouched.</summary>
    [Fact]
    public async Task Setting_TenantComesFromTheToken_NeverFromTheRequest()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenantA = held.Tenant;
        var tenantB = held.Other!;
        using var adminA = await tenantA.ClientAsync(_factory, "Admin");
        try
        {
            var put = await adminA.PutAsJsonAsync($"/api/v1/tenant/approval-settings?tenantId={tenantB.TenantId}", new { requireSecondPerson = false, tenantId = tenantB.TenantId });
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);

            Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantApprovalSettings WHERE TenantId = @T AND RequireSecondPerson = 0", ("@T", tenantA.TenantId)));
            Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantApprovalSettings WHERE TenantId = @T AND RequireSecondPerson = 0", ("@T", tenantB.TenantId)));
        }
        finally
        {
            await adminA.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = true });
        }
    }
}
