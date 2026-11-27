// File: CredentialLoginService.cs
// The service behind "logins by name" (build-browser-connection-wizard A4; threat note docs/architecture/threat-models/credential-logins.md; extended by build-project-connections D7 and D9). A user
// (the caller, the controller, checked connectors.manage, or for a PROJECT login that the caller administers the project; tenant and user come from the validated principal, never from a request)
// can ADD a login (a username and password for a Browser, SQL Server or Mailbox connection) or REPLACE one. The platform derives the target type from the connection type and the scope name from
// the connection name (a project login: from "<project name> <connection name>"); the client never sends either. The secret goes straight to the write-only vault port and is dropped: it is never
// stored in the platform database, never returned, never logged, never audited, never placed in an exception message.
//
// Order of an add (every refusal after authorisation is audited Denied, best effort):
//   validate -> derive the scope -> require a login store -> rate limit -> asset name free -> REQUIRED audit Granted (no audit row, nothing stored) -> reserve the scope row ->
//   write the secret -> record LoginWrittenAt -> create the Credential asset (kind UsernamePassword). A failure after the Granted row writes an Error row with a fixed code.
// Deviation from the brief's wording, recorded in the threat note: LoginWrittenAt is set right after the vault write and BEFORE the asset is created. A scope row that never got a
// login written is reusable by the next add; if the write-time mark came last, a failure of that mark would leave a live asset pointing at a scope the next add could overwrite.
// Replace follows the same order with its own event, for a Credential asset whose pair is a scope THIS tenant registered.
//
// Revision cycle 1 (Security findings): (SE-L01) replacing a login whose pair is used by ANY Active revision of the tenant (archived connections count too) also needs connectors.publish,
// checked server-side (403 PUBLISH_REQUIRED, audited Denied); the replaced audit rows carry activeConnectionCount (a count only) and the replace is stamped so the Console can show who replaced
// it and when. (SE-L03) an add holds a per-(tenant, target, scope) lock from re-reading the scope state through marking the login written, so two adds cannot share a reservation.
// (SE-L05) a per-user budget of REFUSED attempts is checked first; beyond it the answer is 429 LOGIN_RATE_LIMITED and NO audit row is written (the budget's rows are the trail).
//
// build-project-connections: (D7) "in use" also counts connections whose live project link has an APPROVED revision on the login's pair, so replacing a login a link uses needs connectors.publish
// (SE-P04: any Active connection revision or any Approved link revision of any project); (D7) an add may carry a projectId: the caller must reach the project (404) and administer it (403
// PROJECT_ADMIN_REQUIRED), connectors.manage is not required, the asset is created in that project with kind UsernamePassword and the registry row records the project; a project admin may replace
// a login only when the registry row's project equals the asset's project and the caller administers it, otherwise connectors.manage is required (a caller without it is 403 FORBIDDEN, whether or
// not the asset exists, so the answer reveals nothing); (SE-P03) a candidate scope is Taken when ANY connection revision, Credential asset, link revision, workflow declaration or registry row of
// the tenant names the pair, so an add never overwrites a vault entry something else reads; (SE-P12) the audit rows carry the project id; (A6) the usage route lists, by PAIR, every connection
// and link a login reaches.

using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>Adds, replaces and lists saved logins.</summary>
public sealed class CredentialLoginService
{
    /// <summary>The project name shown for a link of a project the caller cannot reach (SE-P08).</summary>
    public const string AnotherProject = "Another project";

    private const string StoreMessage = "This platform's vault does not take logins from the Console yet. Ask your platform team to store the login for ";

    private readonly ICredentialLoginScopes _scopes;
    private readonly ICredentialLoginAssetReader _assets;
    private readonly ICredentialLoginAssetCreator _creator;
    private readonly ICredentialLoginProjectAccess _access;
    private readonly ICredentialLoginVault _vault;
    private readonly ICredentialLoginAudit _audit;
    private readonly ICredentialLoginRateLimiter _limiter;
    private readonly ILogger<CredentialLoginService> _logger;
    private readonly ICredentialLoginUsageReader? _usage;

    /// <summary>Creates the service.</summary>
    /// <param name="scopes">The tenant scope registry.</param>
    /// <param name="assets">Reads Credential assets.</param>
    /// <param name="creator">Creates the Credential asset through the Assets service.</param>
    /// <param name="access">The caller's project reach.</param>
    /// <param name="vault">The write-only login vault.</param>
    /// <param name="audit">The audit port.</param>
    /// <param name="limiter">The rate limiter.</param>
    /// <param name="logger">Logs outcomes by code and id only.</param>
    /// <param name="usage">Reads where a pair is used (the usage route); null in a host that does not serve it.</param>
    public CredentialLoginService(
        ICredentialLoginScopes scopes,
        ICredentialLoginAssetReader assets,
        ICredentialLoginAssetCreator creator,
        ICredentialLoginProjectAccess access,
        ICredentialLoginVault vault,
        ICredentialLoginAudit audit,
        ICredentialLoginRateLimiter limiter,
        ILogger<CredentialLoginService> logger,
        ICredentialLoginUsageReader? usage = null)
    {
        _scopes = scopes;
        _assets = assets;
        _creator = creator;
        _access = access;
        _vault = vault;
        _audit = audit;
        _limiter = limiter;
        _logger = logger;
        _usage = usage;
    }

    /// <summary>Tells the Console whether a login can be added here.</summary>
    /// <returns>CanAdd with LOGIN_STORE_NOT_CONFIGURED as the reason when the platform has no login store.</returns>
    public CredentialLoginCapabilities GetCapabilities() =>
        _vault.CanStore ? new CredentialLoginCapabilities(true, null) : new CredentialLoginCapabilities(false, "LOGIN_STORE_NOT_CONFIGURED");

    /// <summary>Lists the saved logins (Credential assets) of one connection type that the caller can reach. Never a value.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="connectionType">browser, sql-server or mailbox.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Tenant-wide assets plus project assets of projects the caller can reach, by name.</returns>
    /// <exception cref="CredentialLoginException">LOGIN_TYPE_NOT_SUPPORTED (400) for any other connection type.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Map the connection type to the target type (anything else is 400 LOGIN_TYPE_NOT_SUPPORTED).
    /// 2. Read the tenant's Credential assets of that target type with their connection counts.
    /// 3. Keep tenant-wide rows, and project rows only when IProjectAccessPolicy (through the port) says the caller can reach the project (one check per project).
    /// </remarks>
    public async Task<IReadOnlyList<SavedLogin>> ListAsync(Guid tenantId, Guid userId, string? connectionType, CancellationToken cancellationToken)
    {
        if (!CredentialLoginRules.TryMapTargetType(connectionType, out var target))
        {
            throw Unsupported();
        }

        var rows = await _assets.ListAsync(tenantId, target, cancellationToken).ConfigureAwait(false);
        var reach = new Dictionary<Guid, bool>();
        var list = new List<SavedLogin>();
        foreach (var row in rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (row.ProjectId is { } project)
            {
                if (!reach.TryGetValue(project, out var allowed))
                {
                    allowed = await _access.CanAccessAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false);
                    reach[project] = allowed;
                }

                if (!allowed)
                {
                    continue;
                }
            }

            list.Add(new SavedLogin(row.AssetId, row.Name, row.ProjectId, row.TargetType, row.ScopeName, row.ConnectionCount, row.ActiveConnectionCount));
        }

        return list;
    }

    /// <summary>Adds a tenant login (no project): see <see cref="AddAsync(Guid, Guid, string?, string?, string?, LoginCredentials, Guid?, CancellationToken)"/>.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="connectionType">browser, sql-server or mailbox.</param>
    /// <param name="connectionName">The connection the login is for (the scope is derived from it).</param>
    /// <param name="loginName">The Credential asset's name.</param>
    /// <param name="credentials">The username and password (dropped when this returns).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new asset id, its name, and the derived target type and scope name.</returns>
    public Task<StoredLogin> AddAsync(
        Guid tenantId, Guid userId, string? connectionType, string? connectionName, string? loginName, LoginCredentials credentials, CancellationToken cancellationToken) =>
        AddAsync(tenantId, userId, connectionType, connectionName, loginName, credentials, null, cancellationToken);

    /// <summary>Adds a login: derives the scope, stores the secret in the vault and creates the Credential asset.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="connectionType">browser, sql-server or mailbox.</param>
    /// <param name="connectionName">The connection the login is for (the scope is derived from it).</param>
    /// <param name="loginName">The Credential asset's name.</param>
    /// <param name="credentials">The username and password (dropped when this returns).</param>
    /// <param name="projectId">The project the login is added for, or null for a tenant (shared) login. The caller must reach and administer it (the controller has not checked connectors.manage for this path).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new asset id, its name, and the derived target type and scope name.</returns>
    /// <exception cref="CredentialLoginException">The coded refusal (400 LOGIN_TYPE_NOT_SUPPORTED, 400 LOGIN_INVALID, 404 NOT_FOUND, 403 PROJECT_ADMIN_REQUIRED, 409 LOGIN_SCOPE_EXHAUSTED, 501 LOGIN_STORE_NOT_CONFIGURED, 429 LOGIN_RATE_LIMITED, 409 LOGIN_NAME_TAKEN, 503 LOGIN_STORE_UNAVAILABLE, 409 LOGIN_SCOPE_CONFLICT, 500 LOGIN_FAILED).</exception>
    /// <remarks>
    /// Steps:
    /// 0. (first of all, SE-L05) A user who has used up the refused-attempt budget gets 429 LOGIN_RATE_LIMITED with no audit row.
    /// 1. Validate the type, the names and the credentials (a value is never echoed; the field name is). With a project: it must exist and be reachable (the same 404 as a missing one) and
    ///    administered by the caller (403 PROJECT_ADMIN_REQUIRED); its name leads the derivation.
    /// 2. Derive the scope: the base from "[project name ]connection name", then -2 to -99 while the pair is Taken (SE-P03: the platform list, a written tenant row, or ANY connection revision, Credential
    ///    asset, link revision, declaration or registry row of the tenant); none left is 409 LOGIN_SCOPE_EXHAUSTED.
    /// 3. Require a login store (501), take a rate-limit slot (429) and require the asset name to be free at the project scope and the tenant scope (409).
    /// 4. Write the REQUIRED Granted audit record first (it carries the project id); when it cannot be written nothing is stored (the exception propagates and the host answers 503).
    /// 5. Take the per-scope lock (not granted is 409 LOGIN_SCOPE_CONFLICT, SE-L03), read the scope state again under it (taken is the same conflict), reserve the scope row with the project (a row left by
    ///    this caller's earlier failed attempt for the same project is reused; nobody else holds it), write the secret, record LoginWrittenAt, then create the Credential asset; the lock is released on every path.
    /// 6. A failure after step 4 writes an Error record with a fixed code and answers with a fixed message.
    /// </remarks>
    public async Task<StoredLogin> AddAsync(
        Guid tenantId, Guid userId, string? connectionType, string? connectionName, string? loginName, LoginCredentials credentials, Guid? projectId, CancellationToken cancellationToken)
    {
        const LoginAuditAction action = LoginAuditAction.Stored;
        RefuseWhenBudgetSpent(userId, tenantId);
        if (!CredentialLoginRules.TryMapTargetType(connectionType, out var target))
        {
            throw await RefuseAsync(action, tenantId, userId, Unsupported(), null, null, null, projectId: projectId).ConfigureAwait(false);
        }

        if (!CredentialLoginRules.IsValidName(connectionName))
        {
            throw await RefuseAsync(action, tenantId, userId, Invalid("connectionName"), target, null, null, projectId: projectId).ConfigureAwait(false);
        }

        if (!CredentialLoginRules.IsValidName(loginName))
        {
            throw await RefuseAsync(action, tenantId, userId, Invalid("loginName"), target, null, null, projectId: projectId).ConfigureAwait(false);
        }

        if (CredentialLoginRules.ValidateCredentials(credentials.Username, credentials.Password) is { } badField)
        {
            throw await RefuseAsync(action, tenantId, userId, Invalid(badField), target, null, null, projectId: projectId).ConfigureAwait(false);
        }

        var derivationName = connectionName!.Trim();
        if (projectId is { } project)
        {
            var projectName = await _assets.FindProjectNameAsync(tenantId, project, cancellationToken).ConfigureAwait(false);
            if (projectName is null || !await _access.CanAccessAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false))
            {
                throw await RefuseAsync(action, tenantId, userId, NotFound(), target, null, null, projectId: projectId).ConfigureAwait(false);
            }

            if (!await _access.CanAdministerAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false))
            {
                throw await RefuseAsync(action, tenantId, userId, ProjectAdminRequired(), target, null, null, projectId: projectId).ConfigureAwait(false);
            }

            derivationName = projectName.Trim() + " " + derivationName;
        }

        var baseScope = CredentialLoginRules.DeriveScope(derivationName);
        string? scope = null;
        var state = LoginScopeState.Free;
        for (var attempt = 1; attempt <= CredentialLoginRules.MaxSuffix; attempt++)
        {
            var candidate = CredentialLoginRules.Candidate(baseScope, attempt);
            state = await _scopes.GetStateAsync(tenantId, target, candidate, userId, projectId, cancellationToken).ConfigureAwait(false);
            if (state != LoginScopeState.Taken)
            {
                scope = candidate;
                break;
            }
        }

        if (scope is null)
        {
            throw await RefuseAsync(
                action, tenantId, userId, new CredentialLoginException("LOGIN_SCOPE_EXHAUSTED", 409, "Too many logins already use a name like this one. Choose a different connection name."), target, null, null, projectId: projectId).ConfigureAwait(false);
        }

        if (!_vault.CanStore)
        {
            throw await RefuseAsync(action, tenantId, userId, NotConfigured(scope), target, scope, null, projectId: projectId).ConfigureAwait(false);
        }

        if (!_limiter.TryAcquire(tenantId, userId))
        {
            throw await RefuseAsync(action, tenantId, userId, RateLimited(), target, scope, null, projectId: projectId).ConfigureAwait(false);
        }

        var loginAssetName = loginName!.Trim();
        var taken = await _assets.FindTenantAssetIdByNameAsync(tenantId, loginAssetName, cancellationToken).ConfigureAwait(false) is not null
            || (projectId is not null && await _assets.FindAssetIdAsync(tenantId, projectId, loginAssetName, cancellationToken).ConfigureAwait(false) is not null);
        if (taken)
        {
            throw await RefuseAsync(action, tenantId, userId, new CredentialLoginException("LOGIN_NAME_TAKEN", 409, "A shared asset with this name already exists. Choose another login name."), target, scope, null, projectId: projectId).ConfigureAwait(false);
        }

        await GrantAsync(action, tenantId, target, scope, null, cancellationToken, projectId: projectId).ConfigureAwait(false);

        string stage = "SCOPE_RESERVE_FAILED";
        IAsyncDisposable? scopeLock = null;
        try
        {
            // SE-L03: nobody waits; a second add of the same scope while the first is between reserve and mark gets LOGIN_SCOPE_CONFLICT. The state is read again UNDER the lock, so a
            // reservation is reused only when no other add holds it, and a scope another add finished in the meantime is refused.
            scopeLock = await _scopes.TryLockAsync(tenantId, target, scope, cancellationToken).ConfigureAwait(false);
            if (scopeLock is not null)
            {
                state = await _scopes.GetStateAsync(tenantId, target, scope, userId, projectId, cancellationToken).ConfigureAwait(false);
            }

            if (scopeLock is null
                || state == LoginScopeState.Taken
                || (state == LoginScopeState.Free && !await _scopes.TryReserveAsync(tenantId, userId, target, scope, projectId, cancellationToken).ConfigureAwait(false)))
            {
                await FailAsync(action, tenantId, "SCOPE_CONFLICT", target, scope, null, projectId: projectId).ConfigureAwait(false);
                throw new CredentialLoginException("LOGIN_SCOPE_CONFLICT", 409, "Another login took this name a moment ago. Try again.") { AuditWritten = true };
            }

            stage = "VAULT_WRITE_FAILED";
            await _vault.StoreAsync(tenantId, target, scope, credentials, cancellationToken).ConfigureAwait(false);
            stage = "SCOPE_MARK_FAILED";
            await _scopes.MarkLoginWrittenAsync(tenantId, userId, target, scope, cancellationToken).ConfigureAwait(false);
            stage = "ASSET_CREATE_FAILED";
            var assetId = await _creator.CreateAsync(tenantId, loginAssetName, target, scope, projectId, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Credential login stored: asset {AssetId}, target type {TargetType}, project {ProjectId}, tenant {TenantId}, user {UserId}.", assetId, target, projectId, tenantId, userId);
            return new StoredLogin(assetId, loginAssetName, target, scope);
        }
        catch (CredentialLoginException ex) when (ex.AuditWritten)
        {
            throw;
        }
        catch (CredentialLoginException ex)
        {
            await FailAsync(action, tenantId, ex.Code, target, scope, null, projectId: projectId).ConfigureAwait(false);
            ex.AuditWritten = true;
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await FailAsync(action, tenantId, stage, target, scope, null, projectId: projectId).ConfigureAwait(false);
            _logger.LogError("Credential login add failed at {Stage} ({FailureType}) for tenant {TenantId}.", stage, ex.GetType().Name, tenantId);
            throw FailureFor(stage);
        }
        finally
        {
            if (scopeLock is not null)
            {
                await scopeLock.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Replaces a login for a caller who holds connectors.manage: see <see cref="ReplaceAsync(Guid, Guid, Guid, LoginCredentials, bool, bool, CancellationToken)"/>.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="credentials">The new username and password (dropped when this returns).</param>
    /// <param name="canPublish">Whether the caller holds connectors.publish.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public Task ReplaceAsync(Guid tenantId, Guid userId, Guid assetId, LoginCredentials credentials, bool canPublish, CancellationToken cancellationToken) =>
        ReplaceAsync(tenantId, userId, assetId, credentials, canPublish, true, cancellationToken);

    /// <summary>Replaces the stored login of a Credential asset whose pair is a scope this tenant registered.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="credentials">The new username and password (dropped when this returns).</param>
    /// <param name="canPublish">Whether the caller holds connectors.publish (resolved by the controller from the caller's database personas; never from the request). SE-L01 and SE-P04: required when an Active connection revision or an Approved link revision uses the pair.</param>
    /// <param name="canManage">Whether the caller holds connectors.manage (resolved the same way). Without it the caller must administer the project the login was added for (SE-P04).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="CredentialLoginException">403 FORBIDDEN (no connectors.manage and not the project admin of the login's project), 403 PUBLISH_REQUIRED (the pair is used by an Active connection or an Approved link and the caller lacks connectors.publish), 404 NOT_FOUND (missing, another tenant's, a project the caller cannot reach, a platform-list scope or a type that takes no login: all the same), 400 LOGIN_INVALID, 501, 429, 503.</exception>
    /// <remarks>
    /// Steps:
    /// 0. (first of all, SE-L05) a user who has used up the refused-attempt budget gets 429 with no audit row.
    /// 1. Validate the credentials.
    /// 2. Find the Credential asset in the tenant; a project asset needs project reach; its target type must be Browser, Relational or Mailbox and its pair must be a scope THIS tenant
    ///    registered. A caller with connectors.manage gets the same 404 for every miss.
    /// 3. SE-P04: a caller without connectors.manage qualifies only when the registry row's project equals the asset's project and the caller administers it; every other case (including a
    ///    missing asset) is the same 403 FORBIDDEN, so nothing is revealed.
    /// 4. SE-L01 / SE-P04: when any Active revision (archived connections too) or any Approved revision of a live link uses the pair, require connectors.publish (403 PUBLISH_REQUIRED, audited Denied with the count); a pair used by Drafts or Pending links only stays as is.
    /// 5. Require a login store (501) and a rate-limit slot (429).
    /// 6. Write the REQUIRED Granted audit record (with the count and the project); then write the secret and record LoginWrittenAt plus the replaced marker. A failure writes an Error record with a fixed code.
    /// </remarks>
    public async Task ReplaceAsync(Guid tenantId, Guid userId, Guid assetId, LoginCredentials credentials, bool canPublish, bool canManage, CancellationToken cancellationToken)
    {
        const LoginAuditAction action = LoginAuditAction.Replaced;
        RefuseWhenBudgetSpent(userId, tenantId);
        if (CredentialLoginRules.ValidateCredentials(credentials.Username, credentials.Password) is { } badField)
        {
            throw await RefuseAsync(action, tenantId, userId, Invalid(badField), null, null, assetId).ConfigureAwait(false);
        }

        var asset = await _assets.FindAsync(tenantId, assetId, cancellationToken).ConfigureAwait(false);
        var found = asset is not null
            && CredentialLoginRules.IsLoginTargetType(asset.TargetType)
            && (asset.ProjectId is not { } project || await _access.CanAccessAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false))
            && await _scopes.IsTenantRegisteredAsync(tenantId, asset.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
        if (!canManage && !await IsProjectLoginAdminAsync(tenantId, userId, found ? asset : null, cancellationToken).ConfigureAwait(false))
        {
            throw await RefuseAsync(action, tenantId, userId, new CredentialLoginException("FORBIDDEN", 403, "You do not have permission to replace this login."), null, null, assetId).ConfigureAwait(false);
        }

        if (!found)
        {
            throw await RefuseAsync(action, tenantId, userId, NotFound(), null, null, assetId).ConfigureAwait(false);
        }

        var target = asset!.TargetType;
        var scope = asset.ScopeName;
        var activeCount = asset.ActiveConnectionCount;
        if (activeCount > 0 && !canPublish)
        {
            throw await RefuseAsync(
                action, tenantId, userId, new CredentialLoginException("PUBLISH_REQUIRED", 403, "This login is used by an Active connection or an approved project link. Replacing it needs the connectors.publish permission."), target, scope, assetId, activeCount, asset.ProjectId).ConfigureAwait(false);
        }

        if (!_vault.CanStore)
        {
            throw await RefuseAsync(action, tenantId, userId, NotConfigured(scope), target, scope, assetId, activeCount, asset.ProjectId).ConfigureAwait(false);
        }

        if (!_limiter.TryAcquire(tenantId, userId))
        {
            throw await RefuseAsync(action, tenantId, userId, RateLimited(), target, scope, assetId, activeCount, asset.ProjectId).ConfigureAwait(false);
        }

        await GrantAsync(action, tenantId, target, scope, assetId, cancellationToken, activeCount, asset.ProjectId).ConfigureAwait(false);
        var stage = "VAULT_WRITE_FAILED";
        try
        {
            await _vault.StoreAsync(tenantId, target, scope, credentials, cancellationToken).ConfigureAwait(false);
            stage = "SCOPE_MARK_FAILED";
            await _scopes.MarkLoginReplacedAsync(tenantId, userId, target, scope, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Credential login replaced: asset {AssetId}, target type {TargetType}, active connections {ActiveConnections}, tenant {TenantId}, user {UserId}.", assetId, target, activeCount, tenantId, userId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await FailAsync(action, tenantId, stage, target, scope, assetId, activeCount, asset.ProjectId).ConfigureAwait(false);
            _logger.LogError("Credential login replace failed at {Stage} ({FailureType}) for tenant {TenantId}.", stage, ex.GetType().Name, tenantId);
            throw FailureFor(stage);
        }
    }

    /// <summary>Reads where a login is used, for the Credential asset view: by PAIR, never a value, for whoever can SEE the asset (revision cycle 1; see the remarks).</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="canViewAgents">Whether the caller holds agents.view (resolved by the controller from the caller's database personas, never from the request). Always required (SE-A07).</param>
    /// <param name="canSeeSharedUsage">Whether the caller holds assets.manage, connectors.manage or connectors.publish, or is a tenant Admin (resolved the same way). Additionally required for a shared asset (SE-A07).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The name, kind label, scope, when and by whom it was last changed, and the connections and links that use it.</returns>
    /// <exception cref="CredentialLoginException">404 NOT_FOUND (a missing asset, another tenant's, a project asset of a project the caller cannot reach, a Credential asset of a type that takes no login: all the same, before any permission check); 403 FORBIDDEN (no agents.view, or a shared asset without a managing permission).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Find the asset FIRST: a Credential asset of the tenant whose target type is Browser, Relational or Mailbox (SE-A08); a project asset needs project reach (project members and tenant Admins). Any miss is the same 404, so a 403 never tells a missing asset from a present one.
    /// 2. SE-A07: require agents.view; a shared asset (no project) additionally requires assets.manage, connectors.manage, connectors.publish or tenant Admin. Otherwise 403 FORBIDDEN (audited by the pipeline).
    /// 3. Read the usage by pair (connections with an Active or Draft revision; live links with an Approved or Pending revision) and the last write marker; map the asset to its kind label and scope.
    /// 4. SE-P08: a link of a project the caller cannot reach shows the project name "Another project" (one row per connection after the masking); a reachable project and a link with no project keep their name.
    /// </remarks>
    public async Task<LoginUsageView> GetUsageAsync(Guid tenantId, Guid userId, Guid assetId, bool canViewAgents, bool canSeeSharedUsage, CancellationToken cancellationToken)
    {
        var usageReader = _usage ?? throw new InvalidOperationException("The usage reader is not registered.");
        var asset = await _assets.FindAsync(tenantId, assetId, cancellationToken).ConfigureAwait(false);
        var found = asset is not null
            && CredentialLoginRules.IsLoginTargetType(asset.TargetType)
            && (asset.ProjectId is not { } project || await _access.CanAccessAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false));
        if (!found)
        {
            throw NotFound();
        }

        if (!canViewAgents || (asset!.ProjectId is null && !canSeeSharedUsage))
        {
            throw new CredentialLoginException("FORBIDDEN", 403, "You do not have permission to see where this login is used.");
        }

        var usage = await usageReader.ReadAsync(tenantId, asset!.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
        var reach = new Dictionary<Guid, bool>();
        var rows = new List<LoginUsageRow>();
        foreach (var row in usage.Rows)
        {
            var visible = row with { ProjectId = null };
            if (row.Via == "link" && row.ProjectId is { } linkProject)
            {
                if (!reach.TryGetValue(linkProject, out var allowed))
                {
                    allowed = await _access.CanAccessAsync(tenantId, userId, linkProject, cancellationToken).ConfigureAwait(false);
                    reach[linkProject] = allowed;
                }

                if (!allowed)
                {
                    visible = visible with { ProjectName = AnotherProject };
                }
            }

            if (!rows.Contains(visible))
            {
                rows.Add(visible);
            }
        }

        return new LoginUsageView(
            asset.Name, CredentialKindRule.KindLabel(asset.TargetType, asset.Kind), asset.ProjectId is null ? "shared" : "project", usage.LastChangedAt, usage.LastChangedByName, rows);
    }

    /// <summary>SE-P04: whether a caller without connectors.manage may replace or inspect this login: it was added for the asset's own project and the caller administers that project.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="asset">The asset, or null when it was not found or not eligible.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the caller qualifies.</returns>
    /// <remarks>Steps: a project asset only; the registry row's project must equal the asset's project; the caller must administer that project (IProjectAccessPolicy through the port).</remarks>
    private async Task<bool> IsProjectLoginAdminAsync(Guid tenantId, Guid userId, CredentialAssetRow? asset, CancellationToken cancellationToken)
    {
        if (asset?.ProjectId is not { } project)
        {
            return false;
        }

        var registration = await _scopes.FindRegistrationAsync(tenantId, asset.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
        return registration.Registered && registration.ProjectId == project
            && await _access.CanAdministerAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the REQUIRED Granted record; a failure means nothing is stored.</summary>
    /// <param name="action">Stored or Replaced.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="target">The target type.</param>
    /// <param name="scope">The scope name.</param>
    /// <param name="assetId">The asset id when known.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="activeConnectionCount">The count of connections using the pair, for a replace.</param>
    /// <param name="projectId">The project, when the login is a project login.</param>
    /// <remarks>Steps: append the Granted record with required = true. A failure PROPAGATES UNCHANGED (nothing has been stored yet); the host's audited-endpoint pipeline turns the audit write failure into 503 and queues its own Error row.</remarks>
    private Task GrantAsync(LoginAuditAction action, Guid tenantId, string target, string scope, Guid? assetId, CancellationToken cancellationToken, int? activeConnectionCount = null, Guid? projectId = null) =>
        _audit.RecordAsync(new LoginAuditEvent(action, LoginAuditOutcome.Granted, null, tenantId, target, scope, assetId, activeConnectionCount, projectId), required: true, cancellationToken);

    /// <summary>Answers 429 with no audit row when the user has used up the refused-attempt budget (SE-L05).</summary>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="tenantId">The caller's tenant (for the operational log only).</param>
    /// <exception cref="CredentialLoginException">429 LOGIN_RATE_LIMITED, marked audited so the host adds nothing.</exception>
    /// <remarks>Steps: ask the limiter; when spent, tell the audit port to suppress the pipeline's own record, log by ids only, and throw. Nothing is recorded, so the window drains on its own.</remarks>
    private void RefuseWhenBudgetSpent(Guid userId, Guid tenantId)
    {
        if (!_limiter.RefusalBudgetExhausted(userId))
        {
            return;
        }

        _audit.SuppressPipelineRecord();
        _logger.LogWarning("Credential login attempt refused without an audit row: refused-attempt budget spent for user {UserId} in tenant {TenantId}.", userId, tenantId);
        throw new CredentialLoginException("LOGIN_RATE_LIMITED", 429, "Too many logins were added or replaced recently. Wait a few minutes and try again.") { AuditWritten = true };
    }

    /// <summary>Writes a best-effort Denied record for a refusal and returns the exception to throw.</summary>
    /// <param name="action">Stored or Replaced.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller (counted against the refused-attempt budget).</param>
    /// <param name="exception">The refusal.</param>
    /// <param name="target">The target type when known.</param>
    /// <param name="scope">The scope name when known.</param>
    /// <param name="assetId">The asset id when known.</param>
    /// <param name="activeConnectionCount">The count of connections using the pair, when known.</param>
    /// <param name="projectId">The project, when known.</param>
    /// <returns>The same exception, marked as audited.</returns>
    private async Task<CredentialLoginException> RefuseAsync(
        LoginAuditAction action, Guid tenantId, Guid userId, CredentialLoginException exception, string? target, string? scope, Guid? assetId, int? activeConnectionCount = null, Guid? projectId = null)
    {
        _limiter.RecordRefusal(userId);
        await WriteBestEffortAsync(new LoginAuditEvent(action, LoginAuditOutcome.Denied, exception.Code, tenantId, target, scope, assetId, activeConnectionCount, projectId)).ConfigureAwait(false);
        exception.AuditWritten = true;
        return exception;
    }

    /// <summary>Writes a best-effort Error record for a failure after the Granted record.</summary>
    /// <param name="action">Stored or Replaced.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="reason">The fixed reason code.</param>
    /// <param name="target">The target type.</param>
    /// <param name="scope">The scope name.</param>
    /// <param name="assetId">The asset id when known.</param>
    /// <param name="activeConnectionCount">The count of connections using the pair, when known.</param>
    /// <param name="projectId">The project, when known.</param>
    private Task FailAsync(LoginAuditAction action, Guid tenantId, string reason, string target, string scope, Guid? assetId, int? activeConnectionCount = null, Guid? projectId = null) =>
        WriteBestEffortAsync(new LoginAuditEvent(action, LoginAuditOutcome.Error, reason, tenantId, target, scope, assetId, activeConnectionCount, projectId));

    /// <summary>Writes a non-required record; a failure is logged by exception type and never changes the answer.</summary>
    /// <param name="auditEvent">The record.</param>
    private async Task WriteBestEffortAsync(LoginAuditEvent auditEvent)
    {
        try
        {
            await _audit.RecordAsync(auditEvent, required: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Credential login audit record could not be written ({FailureType}); the decision stands.", ex.GetType().Name);
        }
    }

    /// <summary>The 400 for a connection type that takes no login by name.</summary>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException Unsupported() =>
        new("LOGIN_TYPE_NOT_SUPPORTED", 400, "Logins by name are available for Browser, SQL Server and Mailbox connections only.");

    /// <summary>The 400 for an invalid field; the message names the field, never its value.</summary>
    /// <param name="field">The field name.</param>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException Invalid(string field) =>
        new("LOGIN_INVALID", 400, "The " + field + " is missing or not acceptable.", field);

    /// <summary>The one 404 of every missing or unreachable asset or project.</summary>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException NotFound() =>
        new("NOT_FOUND", 404, "The requested item was not found.");

    /// <summary>The 403 for a caller who does not administer the project a login is added for.</summary>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException ProjectAdminRequired() =>
        new("PROJECT_ADMIN_REQUIRED", 403, "Only a project admin of this project (or an administrator) can add a login for it.");

    /// <summary>The 501 for a platform with no login store.</summary>
    /// <param name="scope">The derived scope the platform team would store the login for.</param>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException NotConfigured(string scope) =>
        new("LOGIN_STORE_NOT_CONFIGURED", 501, StoreMessage + scope + ".");

    /// <summary>The 429 for a rate-limit hit.</summary>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException RateLimited() =>
        new("LOGIN_RATE_LIMITED", 429, "Too many logins were added or replaced recently. Wait a few minutes and try again.");

    /// <summary>Maps a failed stage to its fixed answer.</summary>
    /// <param name="stage">The stage code.</param>
    /// <returns>The refusal to throw (already audited).</returns>
    private static CredentialLoginException FailureFor(string stage) =>
        stage == "VAULT_WRITE_FAILED"
            ? new CredentialLoginException("LOGIN_STORE_UNAVAILABLE", 503, "The vault could not take the login. Nothing was saved; try again shortly.") { AuditWritten = true }
            : new CredentialLoginException("LOGIN_FAILED", 500, "The login could not be saved.") { AuditWritten = true };
}
