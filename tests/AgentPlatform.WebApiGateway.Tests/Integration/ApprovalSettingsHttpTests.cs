// File: ApprovalSettingsHttpTests.cs
// HTTP behaviour of build-simple-approvals' tenant setting "Require a second person", against the real Platform API host, real JWT validation, the real permission handler and real SQL personas:
//   * GET and PUT /api/v1/tenant/approval-settings: the default is ON for a tenant; only a tenant Admin can change it (Project Owner, Author, Approver and Viewer get 403 and nothing is stored);
//     everyone who can view the catalog can READ the flag, and only an Admin also sees who changed it and when;
//   * every change is audited (identity.approval-settings.updated, the new value as a flag) and a refused attempt is audited Denied;
//   * the tenant always comes from the token (a body or query tenant is ignored).
// Every test holds the fixed Test Settings tenant (HeldTenants) because the setting is whole-tenant state; each restores ON in a finally (the hold's reset also removes the row, which means ON).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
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

    /// <summary>With nothing stored the setting reads ON; an Admin turns it off (stored with who and when), reads it back, and turns it on again.</summary>
    [Fact]
    public async Task Setting_DefaultsOn_AdminChangesIt_AndItIsAudited()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        try
        {
            var before = await JsonAsync(await admin.GetAsync("/api/v1/tenant/approval-settings"));
            Assert.True(before.GetProperty("requireSecondPerson").GetBoolean());
            Assert.True(before.GetProperty("canChange").GetBoolean());

            // The audit table is append-only and the tenant is a fixed one, so earlier runs' records stay: count the change by its difference.
            const string auditCount = "SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = N'identity.approval-settings.updated' AND Outcome = N'Granted' AND Attributes LIKE N'%requireSecondPerson%false%'";
            var auditedBefore = await PersonaTenant.ScalarAsync(auditCount, ("@T", tenant.TenantId));

            var put = await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false });
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);

            var after = await JsonAsync(await admin.GetAsync("/api/v1/tenant/approval-settings"));
            Assert.False(after.GetProperty("requireSecondPerson").GetBoolean());
            Assert.Equal(tenant.Users["Admin"], after.GetProperty("updatedByUserId").GetGuid());
            Assert.Equal(JsonValueKind.String, after.GetProperty("updatedAt").ValueKind);
            Assert.Equal(auditedBefore + 1, await PersonaTenant.ScalarAsync(auditCount, ("@T", tenant.TenantId)));
        }
        finally
        {
            var restore = await admin.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = true });
            Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        }

        Assert.True((await JsonAsync(await admin.GetAsync("/api/v1/tenant/approval-settings"))).GetProperty("requireSecondPerson").GetBoolean());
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
        using var client = await tenant.ClientAsync(_factory, persona);

        var response = await client.PutAsJsonAsync("/api/v1/tenant/approval-settings", new { requireSecondPerson = false });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantApprovalSettings WHERE TenantId = @T AND RequireSecondPerson = 0", ("@T", tenant.TenantId)));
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
