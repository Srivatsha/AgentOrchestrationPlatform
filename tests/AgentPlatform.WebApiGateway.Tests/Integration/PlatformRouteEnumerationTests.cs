// File: PlatformRouteEnumerationTests.cs
// The Platform API's route-enumeration guard (build-platform-api-consolidation). It reads the real host's
// EndpointDataSource (the Gateway controllers, the Registry and Approvals minimal APIs and health) and fails when:
//   - an endpoint is neither explicitly anonymous nor a caller policy naming a principal kind AND a permission
//     (a user route open to any signed-in user is a declared exception, "user:*authenticated", and must be allow-listed);
//   - the anonymous set or the authenticated-only set differs from the allow-lists below, in either direction, so a new
//     open route cannot slip in and a stale entry cannot linger;
//   - any service-kind endpoint is outside /internal/v1, any user-kind endpoint is inside it, or a service route does not
//     name a svc.* permission;
//   - the persona matrices no longer cover every Gateway permission route, or the service-gated allow-list drifts from the
//     routes ServiceGatedWritePermissionTests really exercises.

using AgentPlatform.IdentityAccess.Application.Models;

using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Guards that every Platform API route declares its principal kind and permission - see this file's header.</summary>
public sealed class PlatformRouteEnumerationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private const string NoViewCode = "Read open to any member of the caller's own tenant: no *.view permission code exists for this module (only *.manage), the data is tenant-scoped (and project-scoped where it applies) server-side, and it carries no run payloads. Giving it a code needs a new permission and a seed migration, an owner decision.";
    private const string Visible = "Approvals read: no approvals.view code exists, and approvals.resolve would turn the deliberate non-disclosure (a non-assignee gets an empty list or the same 404 as a missing task) into a 403; the assignee rule and project membership inside the service decide what each person sees; tested in the Approvals API suite (GetById_ByViewer_IsTheSame404_AsAMissingTask and the pending/closed tests).";

    /// <summary>Endpoints that are explicitly anonymous, with the reason.</summary>
    private static readonly Dictionary<string, string> AnonymousAllowList = new()
    {
        ["POST api/v1/dev-auth/token"] = "Development token issuer: anonymous by design, mints identity-only tokens, answers 404 outside Development.",
        ["GET api/v1/dev-auth/users"] = "Development sign-in directory: anonymous by design, answers 404 outside Development; tested in TenantSwitcherTests.",
        ["POST api/v1/dev-auth/switch-tenant"] = "Development tenant switch: validates the bearer token itself and tenancy.TenantUsers membership, 404 outside Development; tested in TenantSwitcherTests.",
        ["ANY health"] = "Health check for the orchestrator and load balancer: anonymous, returns no tenant data.",
        ["POST api/v1/triggers/{}/webhook"] = "Webhook trigger: a shared-secret caller with no token; authenticates against the trigger's own secret before the payload is read.",
    };

    /// <summary>User routes open to any signed-in user (no persona permission), with the reason. Key is "METHOD route".</summary>
    private static readonly Dictionary<string, string> AuthenticatedOnlyAllowList = new()
    {
        ["GET api/v1/session/tenants"] = "Identity/session self-service. The caller's own tenant memberships: any authenticated user, derived from the validated sub claim only; tested in TenantSwitcherTests.",
        ["GET api/v1/session/me"] = "Identity/session self-service. The caller's own profile and permission codes: any authenticated member; tested in RunOperationsPermissionTests.",
        ["GET api/v1/projects"] = NoViewCode,
        ["GET api/v1/projects/{}/members"] = NoViewCode,
        ["GET api/v1/queues"] = NoViewCode,
        ["GET api/v1/queues/{}/items"] = NoViewCode,
        ["GET api/v1/queues/{}/items/{}"] = "Same access as listing the queue's items (queue dispatch, step 13): no *.view code exists for queues; the queue's project gate and the tenant filter decide, and an unreachable item is the same 404 as a missing one.",
        ["GET api/v1/queues/{}/items/export"] = "Same access as listing the queue's items (queue dispatch, step 13): the project gate decides, an unreachable queue is the same 404, the export is audited before any byte is written (required audit) and never carries a secret.",
        ["GET api/v1/assets"] = NoViewCode,
        ["GET api/v1/personas"] = NoViewCode,
        ["GET api/v1/personas/assigned/{}"] = NoViewCode,
        ["GET api/v1/approval-tasks/{}"] = Visible,
        ["GET api/v1/approval-tasks/pending"] = Visible,
        ["GET api/v1/approval-tasks/closed"] = Visible,
        ["GET api/v1/credential-scopes"] = "The credential picker (build-connection-wizard; the allowed-hosts screen was retired by build-destination-simplification). Its rule is connectors.manage, answered inside the action by CatalogCallerGuard over the database personas; a persona without it is 403, a service principal is refused; tested in CredentialScopesHttpTests (PersonaWithoutConnectorsManage_Is403, ServicePrincipal_Refused, Picker_ListsCatalogScopes).",
        ["GET api/v1/credential-logins/capabilities"] = LoginRule,
        ["GET api/v1/credential-logins"] = LoginRule,
        ["POST api/v1/credential-logins"] = LoginRule + " POST also needs assets.manage (the Credential asset is created through the Assets service), checked in the action BEFORE anything is created. Revision 3: it takes NO value (a value member is 400 LOGIN_VALUES_NOT_ACCEPTED) and writes nothing to a vault; tested in CredentialLoginsHttpTests.",
        ["PUT api/v1/credential-logins/{}"] = "RETIRED (build-project-connections revision 3): always 410 LOGIN_REPLACE_RETIRED for any authenticated user principal (a service principal is refused 403); the body is never read, nothing is written and no audit row exists; tested in CredentialLoginsHttpTests (Replace_IsRetired_AndTheBodyIsNeverRead).",
        ["POST api/v1/credential-logins/{}/vault-check"] = "Asks the Credential Broker (through the check queue) whether a login is in the vault (build-project-connections revision 3, R3-B3). The same visibility rules as the usage route, decided inside the action and the service over the database personas: the asset is resolved first (a missing asset, another tenant's and an unreachable project's are the same 404), then agents.view is required (403) and a shared login also needs a managing permission or tenant Admin; 429 VAULT_CHECK_RATE_LIMITED; audited Granted (required) or Denied; a service principal is refused; tested in CredentialLoginsHttpTests (VaultCheck_*).",
        ["GET api/v1/credential-logins/{}/vault-check"] = "The latest vault check of a login's pair (revision 3, R3-B3): the same visibility rules as the usage route; a service principal is refused; tested in CredentialLoginsHttpTests (VaultCheck_*).",
        ["GET api/v1/credential-logins/{}/usage"] = "Where a login is used (build-project-connections A6; SE-A07, SE-A08). Decided inside the action and the service over the database personas: the asset is resolved first (a missing asset, another tenant's, an unreachable project's and a non-login type are the same 404), then agents.view is required (403), and a SHARED login also needs assets.manage, connectors.manage, connectors.publish or tenant Admin (403); a project login is for project members and tenant Admins holding agents.view; a service principal is refused; tested in ProjectConnectionLinksHttpTests (UsageRoute_ResolvesTheAssetFirst_ThenRequiresAgentsView_AndForSharedAManagingPermission).",
        ["GET api/v1/connections/{}/project-links"] = LinkRule + " Connection side: connectors.manage or connectors.publish holders, else 404; SE-P08 redaction in the service.",
        ["GET api/v1/projects/{}/connection-links"] = LinkRule + " Project side: IProjectAccessPolicy reach (404 for an unreachable project).",
        ["GET api/v1/projects/{}/linkable-connections"] = LinkRule + " Project admins only (404 then 403 PROJECT_ADMIN_REQUIRED).",
        ["GET api/v1/connection-links/choices"] = LinkRule + " Project admins only (a tenant Admin when no project is named).",
        ["POST api/v1/connection-links"] = LinkRule + " Project admins only (a tenant Admin for workflows outside a project); the second person approves.",
        ["PUT api/v1/connection-links/{}"] = LinkRule + " Project admins only; creates a Pending revision.",
        ["POST api/v1/connection-links/revisions/{}/withdraw"] = LinkRule + " Its requester or a tenant Admin (403 WITHDRAW_NOT_ALLOWED).",
        ["DELETE api/v1/connection-links/{}"] = LinkRule + " A project admin, a tenant Admin or a connectors.publish holder; no approval, it only takes access away.",
    };

    private const string LinkRule = "Project connection links (build-project-connections A3). The rule is decided inside IProjectConnectionLinkService from the validated principal (tenant and user never from the request) over IProjectAccessPolicy and the database personas; a service principal is refused; tested in ProjectConnectionLinksHttpTests (NoToken_Is401_AndAServicePrincipalIsRefused, EveryRefusal_IsADeniedRow_WithItsFixedCode, Choices_AndLinkable_Shapes_AndAccess).";

    private const string LoginRule ="Logins by name (build-browser-connection-wizard A4). Its rule is connectors.manage, answered inside the action by CatalogCallerGuard over the database personas (tenant and user from the validated principal); a persona without it is 403, a service principal is refused; tested in CredentialLoginsHttpTests (PersonaWithoutConnectorsManage_Is403, ServicePrincipal_IsRefused, NoToken_Is401).";

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Platform API host.</param>
    public PlatformRouteEnumerationTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    private static bool IsInternal(RouteInfo r) => r.Template.TrimStart('/').StartsWith("internal/v1/", StringComparison.Ordinal);

    /// <summary>Every endpoint is anonymous on purpose or declares a principal kind plus a permission (or the allow-listed authenticated-only form).</summary>
    [Fact]
    public void EveryEndpoint_IsExplicitlyAnonymous_OrDeclaresAPrincipalKindAndPermission()
    {
        var routes = PlatformRoutes.Describe(_factory.Services);
        Assert.NotEmpty(routes);

        var undeclared = routes.Where(r => !r.Anonymous && (!r.HasAuthorizeData || !r.AllCallerPolicies || r.Kind is null)).Select(r => r.Key).ToList();
        Assert.True(undeclared.Count == 0, "Endpoints with no (or an inconsistent) principal kind and permission declaration: " + string.Join(", ", undeclared));

        Assert.All(routes.Where(r => !r.Anonymous && !r.AuthenticatedOnly), r => Assert.False(string.IsNullOrWhiteSpace(r.Permission), $"{r.Key} names no permission"));
    }

    /// <summary>The anonymous set and the authenticated-only set equal their allow-lists exactly.</summary>
    [Fact]
    public void AnonymousAndAuthenticatedOnlyEndpoints_EqualTheirAllowLists()
    {
        var routes = PlatformRoutes.Describe(_factory.Services);

        var anonymous = routes.Where(r => r.Anonymous).Select(r => r.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
        var authOnly = routes.Where(r => r.AuthenticatedOnly).Select(r => r.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.Equal(AnonymousAllowList.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), anonymous);
        Assert.Equal(AuthenticatedOnlyAllowList.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), authOnly);
        Assert.All(AnonymousAllowList.Concat(AuthenticatedOnlyAllowList), entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), $"{entry.Key} has no reason"));
    }

    /// <summary>Service routes live only under /internal/v1 and name a svc.* permission; user routes are never under it; internal routes are service-only.</summary>
    [Fact]
    public void ServiceRoutes_AreOnlyUnderInternal_AndUserRoutesNeverAre()
    {
        var routes = PlatformRoutes.Describe(_factory.Services).Where(r => !r.Anonymous).ToList();

        var serviceOutside = routes.Where(r => r.Kind == PrincipalKind.Service && !IsInternal(r)).Select(r => r.Key).ToList();
        var userInside = routes.Where(r => r.Kind == PrincipalKind.User && IsInternal(r)).Select(r => r.Key).ToList();
        var internalNotService = routes.Where(r => IsInternal(r) && r.Kind != PrincipalKind.Service).Select(r => r.Key).ToList();
        var serviceWithoutSvcCode = routes.Where(r => r.Kind == PrincipalKind.Service && r.Permission?.StartsWith("svc.", StringComparison.Ordinal) != true).Select(r => r.Key).ToList();

        Assert.Empty(serviceOutside);
        Assert.Empty(userInside);
        Assert.Empty(internalNotService);
        Assert.Empty(serviceWithoutSvcCode);
        Assert.Contains(routes, r => r.Kind == PrincipalKind.Service);
    }

    /// <summary>The persona matrices cover every Gateway permission route (no policy route is untested), and nothing else.</summary>
    [Fact]
    public void EveryGatewayPermissionRoute_IsCoveredByAPersonaMatrix()
    {
        // The Registry (api/v1/workflows, api/v1/triggers) and Approvals (api/v1/approval-tasks, internal/v1) route families are covered
        // by their own suites (PermissionEnforcementIntegrationTests, ApprovalsApiIntegrationTests, PrincipalKindHttpTests).
        static bool IsGatewayFamily(string key)
        {
            var path = key[(key.IndexOf(' ') + 1)..];
            return !path.StartsWith("api/v1/workflows", StringComparison.Ordinal)
                && !path.StartsWith("api/v1/triggers", StringComparison.Ordinal)
                && !path.StartsWith("api/v1/approval-tasks", StringComparison.Ordinal)
                && !path.StartsWith("internal/v1", StringComparison.Ordinal);
        }

        var policyRoutes = PlatformRoutes.Describe(_factory.Services)
            .Where(r => !r.Anonymous && !r.AuthenticatedOnly && IsGatewayFamily(r.Key))
            .Select(r => r.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

        var covered = RunOperationsPermissionTests.Routes().Concat(StudioRoutePermissionTests.Routes()).Concat(AgentCatalogRoutePermissionTests.Routes()).Concat(LlmSettingsHttpTests.Routes()).Concat(ConnectorFrameworkHttpTests.Routes()).Concat(ArtifactRoutesHttpTests.Routes()).Concat(AdminUsersHttpTests.Routes()).Concat(SecretHealthHttpTests.Routes()).Concat(TablePreviewHttpTests.Routes()).Concat(AuditEventsHttpTests.Routes()).Concat(ConnectionWizardRoutePermissionTests.Routes()).Concat(IntakeRoutePermissionTests.Routes()).Concat(ProjectConnectionLinksHttpTests.Routes()).Concat(ServiceGatedWritePermissionTests.CoveredRoutes.Select(k => new object[] { k[..k.IndexOf(' ')], k[(k.IndexOf(' ') + 1)..] }))
            .Select(r => PlatformRoutes.Normalize((string)r[0], (string)r[1]))
            .Where(key => !AuthenticatedOnlyAllowList.ContainsKey(key) && !AnonymousAllowList.ContainsKey(key))
            .Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.Equal(policyRoutes, covered);
    }

    /// <summary>The routes now declared with a service-checked write permission are exactly those ServiceGatedWritePermissionTests exercises over HTTP, each with the code its service checks inside.</summary>
    [Fact]
    public void ServiceGatedWrites_DeclareTheirPermissionOnTheRoute_AndAreExactlyThoseTestedOverHttp()
    {
        var gatedCodes = new[] { "projects.manage", "queues.manage", "assets.manage", "personas.manage" };
        var declared = PlatformRoutes.Describe(_factory.Services)
            .Where(r => !r.Anonymous && r.Kind == PrincipalKind.User && r.Permission is not null && gatedCodes.Contains(r.Permission)
                && (r.Key.Contains("api/v1/projects") || r.Key.Contains("api/v1/queues") || r.Key.Contains("api/v1/assets") || r.Key.Contains("api/v1/personas")))
            .Select(r => r.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.Equal(ServiceGatedWritePermissionTests.CoveredRoutes.OrderBy(k => k, StringComparer.Ordinal).ToList(), declared);
    }

    /// <summary>The write routes carry the same permission code their Application service checks inside.</summary>
    [Theory]
    [InlineData("POST api/v1/projects", "projects.manage")]
    [InlineData("PUT api/v1/projects/{}", "projects.manage")]
    [InlineData("POST api/v1/projects/{}/archive", "projects.manage")]
    [InlineData("POST api/v1/projects/{}/restore", "projects.manage")]
    [InlineData("POST api/v1/projects/{}/members", "projects.manage")]
    [InlineData("DELETE api/v1/projects/{}/members/{}", "projects.manage")]
    [InlineData("POST api/v1/queues", "queues.manage")]
    [InlineData("POST api/v1/queues/{}/items", "queues.manage")]
    [InlineData("POST api/v1/queues/{}/items/{}/requeue", "queues.manage")]
    [InlineData("PUT api/v1/assets", "assets.manage")]
    [InlineData("DELETE api/v1/assets/{}", "assets.manage")]
    [InlineData("POST api/v1/personas/assign", "personas.manage")]
    [InlineData("POST api/v1/personas/revoke", "personas.manage")]
    public void ServiceGatedWrite_DeclaresTheServicesOwnPermissionCode(string key, string code)
    {
        var route = Assert.Single(PlatformRoutes.Describe(_factory.Services), r => r.Key == key);
        Assert.Equal(code, route.Permission);
        Assert.Equal(PrincipalKind.User, route.Kind);
    }

    /// <summary>The Agent Hub routes (build-library-console) declare the user principal kind and exactly the permission the owner decided:
    /// archive and unarchive need tools.archive (not tools.manage), and the where-used reads need agents.view.</summary>
    [Theory]
    [InlineData("POST api/v1/tools/{}/archive", "tools.archive")]
    [InlineData("POST api/v1/tools/{}/unarchive", "tools.archive")]
    [InlineData("GET api/v1/tools/{}/usage", "agents.view")]
    [InlineData("GET api/v1/agents/{}/usage", "agents.view")]
    [InlineData("GET api/v1/connectors", "agents.view")]
    [InlineData("GET api/v1/connectors/{}/operations", "agents.view")]
    [InlineData("GET api/v1/node-types", "agents.view")]
    public void AgentHubRoute_DeclaresUserKindAndItsPermission(string key, string code)
    {
        var route = Assert.Single(PlatformRoutes.Describe(_factory.Services), r => r.Key == key);
        Assert.Equal(code, route.Permission);
        Assert.Equal(PrincipalKind.User, route.Kind);
        Assert.False(route.Anonymous);
        Assert.False(route.AuthenticatedOnly);
    }

    /// <summary>
    /// The connector catalog is read-only through the API (owner decision, 2026-11-14): only a runtime registering itself at start
    /// writes it. Every route under api/v1/connectors and api/v1/connector-catalog must be a GET, and the two prefixes must really exist
    /// (so the test cannot pass by finding nothing).
    /// </summary>
    [Fact]
    public void ConnectorCatalogRoutes_AcceptOnlyGet()
    {
        var routes = PlatformRoutes.Describe(_factory.Services)
            .Where(r => r.Key.Contains(" api/v1/connectors", StringComparison.Ordinal) || r.Key.Contains(" api/v1/connector-catalog", StringComparison.Ordinal))
            .ToList();

        Assert.Contains(routes, r => r.Key == "GET api/v1/connectors");
        Assert.Contains(routes, r => r.Key == "GET api/v1/connector-catalog");
        Assert.All(routes, r => Assert.StartsWith("GET ", r.Key, StringComparison.Ordinal));
        Assert.DoesNotContain(PlatformRoutes.Describe(_factory.Services), r =>
            (r.Key.StartsWith("POST ", StringComparison.Ordinal) || r.Key.StartsWith("PUT ", StringComparison.Ordinal)
                || r.Key.StartsWith("PATCH ", StringComparison.Ordinal) || r.Key.StartsWith("DELETE ", StringComparison.Ordinal)
                || r.Key.StartsWith("ANY ", StringComparison.Ordinal))
            && r.Key.Contains("connector", StringComparison.OrdinalIgnoreCase)
            // build-connector-framework: tenant-defined connector DEFINITIONS are authored through the API (maker-checker); the built-in CATALOG stays read-only.
            && !r.Key.Contains(" api/v1/connector-definitions", StringComparison.Ordinal));
    }
}
