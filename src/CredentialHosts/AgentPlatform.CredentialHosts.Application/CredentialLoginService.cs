// File: CredentialLoginService.cs
// The service behind "logins by name" (build-browser-connection-wizard A4; threat note docs/architecture/threat-models/credential-logins.md; extended by build-project-connections D7 and D9 and
// REVISED by revision 3, owner 2026-11-26: logins come only from the vault). A user (the caller, the controller, checked connectors.manage, or for a PROJECT login that the caller administers the
// project; tenant and user come from the validated principal, never from a request) can CREATE a login for a Browser, SQL Server or Mailbox connection: the platform derives the target type from the
// connection type and the scope name from the connection name (a project login: from "<project name> <connection name>"), registers the scope row and creates the Credential asset with a kind. The
// platform NEVER takes, stores, returns, logs, traces or audits a login value: it writes NOTHING to the vault. The answer names the LOGICAL vault entry (CredentialSecretNaming, through ILoginEntryNamer)
// and the secret field names the platform's reader expects, so the vault team can store the login there. Whether it is there is asked through the Credential Broker (the check queue), never by this
// process: the Platform API does not touch a credentials/* entry, not even its metadata.
//
// Order of a create (every refusal after authorisation is audited Denied, best effort):
//   validate -> derive the scope -> rate limit -> asset name free -> REQUIRED audit Granted (no audit row, nothing created) -> reserve the scope row (it records CreatedAsLoginAt, so the pair is Taken from
//   then on, SE-R07) -> create the Credential asset (the kind) -> queue a vault check (best effort). A failure after the Granted row writes an Error row with a fixed code.
// The vault-check routes use the SAME visibility rules as the usage route: the asset is found first (a missing one, another tenant's and an unreachable project's are the same 404), then agents.view
// is required, and a shared asset additionally needs a managing permission. A request is rate limited (10 per user per 10 minutes, 60 per tenant per hour), audited Granted (required) or Denied,
// and answered with the id of the new or already Pending check (one Pending row per tenant and pair).
//
// Revision cycle 1 (Security findings), still in force where it applies: (SE-L03) a create holds a per-(tenant, target, scope) lock from re-reading the scope state through creating the asset, so two creates
// cannot share a reservation. (SE-L05) a per-user budget of REFUSED attempts is checked first; beyond it the answer is 429 LOGIN_RATE_LIMITED and NO audit row is written. (SE-P03) a candidate scope is
// Taken when ANY connection revision, Credential asset, link revision, workflow declaration or registry row of the tenant names the pair, so a create never points at a vault entry something else reads.
// (SE-P12) the audit rows carry the project id. (A6) the usage route lists, by PAIR, every connection and link a login reaches. RETIRED by revision 3: replacing a login (PUT answers 410), the write-only
// vault port, the value-carrying model and the "login stored" write; nothing here has a username or password.

using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>The connection a login is created for: its type and name (the scope is derived from the name) and, when known, its mailbox protocol.</summary>
/// <param name="ConnectionType">browser, sql-server or mailbox.</param>
/// <param name="ConnectionName">The connection's name.</param>
/// <param name="MailboxProtocol">imap or graph for a mailbox connection when known, else null.</param>
public sealed record LoginConnection(string? ConnectionType, string? ConnectionName, string? MailboxProtocol = null);

/// <summary>The answer of a vault-check request.</summary>
/// <param name="CheckId">The new check, or the one already Pending for the pair.</param>
public sealed record VaultCheckRequested(Guid CheckId);

/// <summary>Creates logins (pointers, never values), lists them, requests vault checks and reads where a login is used.</summary>
public sealed class CredentialLoginService
{
    /// <summary>The project name shown for a link of a project the caller cannot reach (SE-P08).</summary>
    public const string AnotherProject = "Another project";

    /// <summary>The fixed plain message of a body that carries a value (a username, password or any other secret field).</summary>
    public const string ValuesNotAcceptedMessage = "Logins are stored in your vault by your vault team; the platform never takes the values.";

    private readonly ICredentialLoginScopes _scopes;
    private readonly ICredentialLoginAssetReader _assets;
    private readonly ICredentialLoginAssetCreator _creator;
    private readonly ICredentialLoginProjectAccess _access;
    private readonly ILoginEntryNamer _namer;
    private readonly ICredentialLoginAudit _audit;
    private readonly ICredentialLoginRateLimiter _limiter;
    private readonly ILogger<CredentialLoginService> _logger;
    private readonly ICredentialLoginUsageReader? _usage;
    private readonly ICredentialPresenceChecks? _checks;
    private readonly IVaultCheckRateLimiter? _checkLimiter;

    /// <summary>Creates the service.</summary>
    /// <param name="scopes">The tenant scope registry.</param>
    /// <param name="assets">Reads Credential assets.</param>
    /// <param name="creator">Creates the Credential asset through the Assets service.</param>
    /// <param name="access">The caller's project reach.</param>
    /// <param name="namer">Builds the logical vault entry name shown to people.</param>
    /// <param name="audit">The audit port.</param>
    /// <param name="limiter">The rate limiter.</param>
    /// <param name="logger">Logs outcomes by code and id only.</param>
    /// <param name="usage">Reads where a pair is used (the usage route); null in a host that does not serve it.</param>
    /// <param name="checks">The vault check queue (the Platform API only inserts and reads rows); null in a host that does not serve checks.</param>
    /// <param name="checkLimiter">The vault check rate limiter; null in a host that does not serve checks.</param>
    public CredentialLoginService(
        ICredentialLoginScopes scopes,
        ICredentialLoginAssetReader assets,
        ICredentialLoginAssetCreator creator,
        ICredentialLoginProjectAccess access,
        ILoginEntryNamer namer,
        ICredentialLoginAudit audit,
        ICredentialLoginRateLimiter limiter,
        ILogger<CredentialLoginService> logger,
        ICredentialLoginUsageReader? usage = null,
        ICredentialPresenceChecks? checks = null,
        IVaultCheckRateLimiter? checkLimiter = null)
    {
        _scopes = scopes;
        _assets = assets;
        _creator = creator;
        _access = access;
        _namer = namer;
        _audit = audit;
        _limiter = limiter;
        _logger = logger;
        _usage = usage;
        _checks = checks;
        _checkLimiter = checkLimiter;
    }

    /// <summary>Tells the Console whether a login can be added here.</summary>
    /// <returns>CanAdd true: the answer comes from the caller's permissions (checked by the controller), because the platform no longer needs a login store (it writes nothing to the vault).</returns>
    public CredentialLoginCapabilities GetCapabilities() => new(true, null);

    /// <summary>Lists the saved logins (Credential assets) of one connection type that the caller can reach. Never a value.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="connectionType">browser, sql-server or mailbox.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Tenant-wide assets plus project assets of projects the caller can reach, by name.</returns>
    /// <param name="mailboxProtocol">imap or graph for a mailbox list (the kind rule then filters exactly as the link choices do); null lists both mailbox shapes; ignored for other types.</param>
    /// <exception cref="CredentialLoginException">LOGIN_TYPE_NOT_SUPPORTED (400) for any other connection type; LOGIN_INVALID (400, field mailboxProtocol) for a protocol other than imap or graph.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Map the connection type to the target type (anything else is 400 LOGIN_TYPE_NOT_SUPPORTED); a mailbox protocol must be imap or graph.
    /// 2. Read the tenant's Credential assets of that target type with their connection counts, and (one set-based query) the latest vault check of every pair of that target type.
    /// 3. Keep only the kinds CredentialKindRule accepts for the connection (so a Graph mailbox never sees a password or unstated login, IMAP never a Microsoft 365 app).
    /// 4. Keep tenant-wide rows, and project rows only when IProjectAccessPolicy (through the port) says the caller can reach the project (one check per project); add kind, kind label and vault state.
    /// </remarks>
    public async Task<IReadOnlyList<SavedLogin>> ListAsync(Guid tenantId, Guid userId, string? connectionType, CancellationToken cancellationToken, string? mailboxProtocol = null)
    {
        if (!CredentialLoginRules.TryMapTargetType(connectionType, out var target))
        {
            throw Unsupported();
        }

        var isMailbox = string.Equals(target, "Mailbox", StringComparison.OrdinalIgnoreCase);
        var protocol = string.IsNullOrWhiteSpace(mailboxProtocol) ? null : mailboxProtocol.Trim().ToLowerInvariant();
        if (isMailbox && protocol is not null && protocol is not ("imap" or CredentialKindRule.GraphProtocol))
        {
            throw new CredentialLoginException("LOGIN_INVALID", 400, "The mailboxProtocol is missing or not acceptable.", "mailboxProtocol");
        }

        var allRows = await _assets.ListAsync(tenantId, target, cancellationToken).ConfigureAwait(false);
        var rows = allRows.Where(r => isMailbox && protocol is null
            ? CredentialKindRule.Accepts(target, "imap", r.TargetType, r.Kind) || CredentialKindRule.Accepts(target, CredentialKindRule.GraphProtocol, r.TargetType, r.Kind)
            : CredentialKindRule.Accepts(target, isMailbox ? protocol : null, r.TargetType, r.Kind)).ToList();
        var notChecked = new VaultCheckState("notChecked", null, null, null);
        var latest = _checks is null || rows.Count == 0
            ? new Dictionary<string, VaultCheckState>(StringComparer.OrdinalIgnoreCase)
            : await _checks.LatestForTargetAsync(tenantId, target, cancellationToken).ConfigureAwait(false);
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

            // SE-R3-02: a pair registered for another project never shows that project's vault state here.
            var provenance = await PairBelongsToAssetAsync(tenantId, row, cancellationToken).ConfigureAwait(false);
            list.Add(new SavedLogin(
                row.AssetId, row.Name, row.ProjectId, row.TargetType, row.ScopeName, row.ConnectionCount, row.ActiveConnectionCount,
                row.Kind, CredentialKindRule.KindLabel(row.TargetType, row.Kind), provenance && latest.TryGetValue(row.ScopeName, out var state) ? state : notChecked));
        }

        return list;
    }

    /// <summary>Creates a login: derives the scope, registers it and creates the Credential asset with its kind. Writes NOTHING to the vault.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="connection">The connection the login is for (type and name; the scope is derived from the name).</param>
    /// <param name="loginName">The Credential asset's name.</param>
    /// <param name="kind">The kind (UsernamePassword, Microsoft365App or ApiCredential).</param>
    /// <param name="projectId">The project the login is created for, or null for a tenant (shared) login. The caller must reach and administer it (the controller has not checked connectors.manage for this path).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new asset, its derived pair, its kind, the logical vault entry name and the secret field names the vault team stores.</returns>
    /// <exception cref="CredentialLoginException">The coded refusal (400 LOGIN_TYPE_NOT_SUPPORTED, 400 LOGIN_INVALID, 400 LOGIN_KIND_NOT_ACCEPTED, 404 NOT_FOUND, 403 PROJECT_ADMIN_REQUIRED, 409 LOGIN_SCOPE_EXHAUSTED, 429 LOGIN_RATE_LIMITED, 409 LOGIN_NAME_TAKEN, 409 LOGIN_SCOPE_CONFLICT, 500 LOGIN_FAILED).</exception>
    /// <remarks>
    /// Steps:
    /// 0. (first of all, SE-L05) A user who has used up the refused-attempt budget gets 429 LOGIN_RATE_LIMITED with no audit row.
    /// 1. Validate the type, the names and the kind (a value is never echoed; the field name is). The kind must be known and one this connection accepts (CredentialKindRule: with a known mailbox protocol the
    ///    exact rule, else the kinds possible for the target type). With a project: it must exist and be reachable (the same 404 as a missing one) and administered by the caller (403 PROJECT_ADMIN_REQUIRED);
    ///    its name leads the derivation.
    /// 2. Derive the scope: the base from "[project name ]connection name", then -2 to -99 while the pair is Taken (SE-P03); none left is 409 LOGIN_SCOPE_EXHAUSTED.
    /// 3. Take a rate-limit slot (429) and require the asset name to be free at the project scope and the tenant scope (409).
    /// 4. Write the REQUIRED Granted audit record first (it carries the project id and the kind); when it cannot be written nothing is created (the exception propagates and the host answers 503).
    /// 5. Take the per-scope lock (not granted is 409 LOGIN_SCOPE_CONFLICT, SE-L03), read the scope state again under it (taken is the same conflict), reserve the scope row with the project (it records
    ///    CreatedAsLoginAt, SE-R07; a legacy row left by this caller's earlier failed attempt for the same project is reused), create the Credential asset with its kind; the lock is released on every path.
    /// 6. Queue a vault check (best effort: a failure is logged by type and the login still stands) and answer with the logical entry name and the field names.
    /// 7. A failure after step 4 writes an Error record with a fixed code and answers with a fixed message.
    /// </remarks>
    public async Task<CreatedLogin> CreateAsync(
        Guid tenantId, Guid userId, LoginConnection connection, string? loginName, string? kind, Guid? projectId, CancellationToken cancellationToken)
    {
        const LoginAuditAction action = LoginAuditAction.Created;
        RefuseWhenBudgetSpent(userId, tenantId);
        if (!CredentialLoginRules.TryMapTargetType(connection.ConnectionType, out var target))
        {
            throw await RefuseAsync(action, tenantId, userId, Unsupported(), null, null, null, projectId: projectId).ConfigureAwait(false);
        }

        if (!CredentialLoginRules.IsValidName(connection.ConnectionName))
        {
            throw await RefuseAsync(action, tenantId, userId, Invalid("connectionName"), target, null, null, projectId: projectId).ConfigureAwait(false);
        }

        if (!CredentialLoginRules.IsValidName(loginName))
        {
            throw await RefuseAsync(action, tenantId, userId, Invalid("loginName"), target, null, null, projectId: projectId).ConfigureAwait(false);
        }

        if (!CredentialKindRule.IsKnownKind(kind))
        {
            throw await RefuseAsync(action, tenantId, userId, Invalid("kind"), target, null, null, projectId: projectId, kind: null).ConfigureAwait(false);
        }

        var kindAccepted = string.IsNullOrEmpty(connection.MailboxProtocol)
            ? CredentialKindRule.IsKindPossibleFor(target, kind)
            : CredentialKindRule.Accepts(target, connection.MailboxProtocol, target, kind);
        if (!kindAccepted)
        {
            throw await RefuseAsync(
                action, tenantId, userId,
                new CredentialLoginException("LOGIN_KIND_NOT_ACCEPTED", 400, "This connection does not accept that kind of login. Only " + CredentialKindRule.OfferedLabel(target, connection.MailboxProtocol) + " logins can be used with it.", "kind"),
                target, null, null, projectId: projectId, kind: kind).ConfigureAwait(false);
        }

        var derivationName = connection.ConnectionName!.Trim();
        if (projectId is { } project)
        {
            var projectName = await _assets.FindProjectNameAsync(tenantId, project, cancellationToken).ConfigureAwait(false);
            if (projectName is null || !await _access.CanAccessAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false))
            {
                throw await RefuseAsync(action, tenantId, userId, NotFound(), target, null, null, projectId: projectId, kind: kind).ConfigureAwait(false);
            }

            if (!await _access.CanAdministerAsync(tenantId, userId, project, cancellationToken).ConfigureAwait(false))
            {
                throw await RefuseAsync(action, tenantId, userId, ProjectAdminRequired(), target, null, null, projectId: projectId, kind: kind).ConfigureAwait(false);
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
                action, tenantId, userId, new CredentialLoginException("LOGIN_SCOPE_EXHAUSTED", 409, "Too many logins already use a name like this one. Choose a different connection name."), target, null, null, projectId: projectId, kind: kind).ConfigureAwait(false);
        }

        if (!_limiter.TryAcquire(tenantId, userId))
        {
            throw await RefuseAsync(action, tenantId, userId, RateLimited(), target, scope, null, projectId: projectId, kind: kind).ConfigureAwait(false);
        }

        var loginAssetName = loginName!.Trim();
        var taken = await _assets.FindTenantAssetIdByNameAsync(tenantId, loginAssetName, cancellationToken).ConfigureAwait(false) is not null
            || (projectId is not null && await _assets.FindAssetIdAsync(tenantId, projectId, loginAssetName, cancellationToken).ConfigureAwait(false) is not null);
        if (taken)
        {
            throw await RefuseAsync(action, tenantId, userId, new CredentialLoginException("LOGIN_NAME_TAKEN", 409, "A shared asset with this name already exists. Choose another login name."), target, scope, null, projectId: projectId, kind: kind).ConfigureAwait(false);
        }

        await GrantAsync(action, tenantId, target, scope, null, cancellationToken, projectId: projectId, kind: kind).ConfigureAwait(false);

        string stage = "SCOPE_RESERVE_FAILED";
        IAsyncDisposable? scopeLock = null;
        try
        {
            // SE-L03: nobody waits; a second create of the same scope while the first is between reserve and asset gets LOGIN_SCOPE_CONFLICT. The state is read again UNDER the lock.
            scopeLock = await _scopes.TryLockAsync(tenantId, target, scope, cancellationToken).ConfigureAwait(false);
            if (scopeLock is not null)
            {
                state = await _scopes.GetStateAsync(tenantId, target, scope, userId, projectId, cancellationToken).ConfigureAwait(false);
            }

            if (scopeLock is null
                || state == LoginScopeState.Taken
                || (state == LoginScopeState.Free && !await _scopes.TryReserveAsync(tenantId, userId, target, scope, projectId, cancellationToken).ConfigureAwait(false)))
            {
                await FailAsync(action, tenantId, "SCOPE_CONFLICT", target, scope, null, projectId: projectId, kind: kind).ConfigureAwait(false);
                throw new CredentialLoginException("LOGIN_SCOPE_CONFLICT", 409, "Another login took this name a moment ago. Try again.") { AuditWritten = true };
            }

            if (state == LoginScopeState.ReservedUnwritten)
            {
                // SE-R3-03: the reused reservation is marked created now (under the lock), so the pair is Taken even if the asset is later deleted.
                await _scopes.MarkCreatedAsync(tenantId, userId, target, scope, cancellationToken).ConfigureAwait(false);
            }

            stage = "ASSET_CREATE_FAILED";
            var assetId = await _creator.CreateAsync(tenantId, loginAssetName, target, scope, projectId, kind!, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Credential login created: asset {AssetId}, target type {TargetType}, kind {Kind}, project {ProjectId}, tenant {TenantId}, user {UserId}.", assetId, target, kind, projectId, tenantId, userId);
            await QueueCheckQuietlyAsync(tenantId, userId, target, scope, cancellationToken).ConfigureAwait(false);
            return new CreatedLogin(assetId, loginAssetName, target, scope, kind!, _namer.EntryName(tenantId, target, scope), CredentialKindRule.SecretFields(kind));
        }
        catch (CredentialLoginException ex) when (ex.AuditWritten)
        {
            throw;
        }
        catch (CredentialLoginException ex)
        {
            await FailAsync(action, tenantId, ex.Code, target, scope, null, projectId: projectId, kind: kind).ConfigureAwait(false);
            ex.AuditWritten = true;
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await FailAsync(action, tenantId, stage, target, scope, null, projectId: projectId, kind: kind).ConfigureAwait(false);
            _logger.LogError("Credential login create failed at {Stage} ({FailureType}) for tenant {TenantId}.", stage, ex.GetType().Name, tenantId);
            throw new CredentialLoginException("LOGIN_FAILED", 500, "The login could not be saved.") { AuditWritten = true };
        }
        finally
        {
            if (scopeLock is not null)
            {
                await scopeLock.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Refuses a create body that carries a login value (a username, password or any other secret field): 400 LOGIN_VALUES_NOT_ACCEPTED, audited Denied, nothing from the body kept.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="projectId">The project the body names, when it is a valid id (for the audit row only).</param>
    /// <returns>The refusal to throw, marked as audited.</returns>
    /// <remarks>Steps: the refused-attempt budget is checked first like every create (429 with no row beyond it); then a best-effort Denied record with the fixed reason code and no value, member name or pair; the fixed plain message is the answer.</remarks>
    public async Task<CredentialLoginException> RefuseValuesAsync(Guid tenantId, Guid userId, Guid? projectId)
    {
        RefuseWhenBudgetSpent(userId, tenantId);
        return await RefuseAsync(
            LoginAuditAction.Created, tenantId, userId, new CredentialLoginException("LOGIN_VALUES_NOT_ACCEPTED", 400, ValuesNotAcceptedMessage), null, null, null, projectId: projectId).ConfigureAwait(false);
    }

    /// <summary>Asks for a vault check of a login's pair: queues a Pending row (or returns the one already Pending) for the Credential Broker to answer. The Platform API never asks the vault.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="canViewAgents">Whether the caller holds agents.view (resolved from database personas, never the request).</param>
    /// <param name="canSeeSharedUsage">Whether the caller holds assets.manage, connectors.manage or connectors.publish, or is a tenant Admin.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The check id.</returns>
    /// <exception cref="CredentialLoginException">404 NOT_FOUND (a missing asset, another tenant's, an unreachable project's asset or a type that takes no login: all the same, before any permission check); 403 FORBIDDEN; 429 VAULT_CHECK_RATE_LIMITED.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Find the asset with the usage route's visibility rules (404 first, then 403).
    /// 2. Take a rate-limit slot (10 per user per 10 minutes, 60 per tenant per hour); beyond it 429 VAULT_CHECK_RATE_LIMITED (audited Denied, best effort).
    /// 3. Write the REQUIRED Granted audit record (nothing is queued without it), then queue the check (an existing Pending row for the pair is returned instead of a new one).
    /// </remarks>
    public async Task<VaultCheckRequested> RequestVaultCheckAsync(Guid tenantId, Guid userId, Guid assetId, bool canViewAgents, bool canSeeSharedUsage, CancellationToken cancellationToken)
    {
        var checks = _checks ?? throw new InvalidOperationException("The vault check queue is not registered.");
        var asset = await FindVaultCheckAssetAsync(tenantId, userId, assetId, canViewAgents, canSeeSharedUsage, cancellationToken).ConfigureAwait(false);
        if (_checkLimiter is not null && !_checkLimiter.TryAcquire(tenantId, userId))
        {
            await WriteBestEffortAsync(new LoginAuditEvent(LoginAuditAction.VaultCheckRequested, LoginAuditOutcome.Denied, "VAULT_CHECK_RATE_LIMITED", tenantId, asset.TargetType, asset.ScopeName, asset.AssetId, null, asset.ProjectId)).ConfigureAwait(false);
            throw new CredentialLoginException("VAULT_CHECK_RATE_LIMITED", 429, "Too many vault checks were requested recently. Wait a few minutes and try again.") { AuditWritten = true };
        }

        await _audit.RecordAsync(
            new LoginAuditEvent(LoginAuditAction.VaultCheckRequested, LoginAuditOutcome.Granted, null, tenantId, asset.TargetType, asset.ScopeName, asset.AssetId, null, asset.ProjectId), required: true, cancellationToken).ConfigureAwait(false);
        var queued = await checks.QueueAsync(tenantId, userId, asset.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
        return new VaultCheckRequested(queued.CheckId);
    }

    /// <summary>Reads the latest vault check of a login's pair (never asks the vault).</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="userId">The caller (validated claims).</param>
    /// <param name="assetId">The Credential asset.</param>
    /// <param name="canViewAgents">Whether the caller holds agents.view.</param>
    /// <param name="canSeeSharedUsage">Whether the caller may see a shared asset's usage.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The latest state, or notChecked.</returns>
    /// <exception cref="CredentialLoginException">404 NOT_FOUND or 403 FORBIDDEN, as for the usage route.</exception>
    /// <remarks>Steps: find the asset with the usage route's visibility rules; read the latest check row of the tenant's pair.</remarks>
    public async Task<VaultCheckState> GetVaultCheckAsync(Guid tenantId, Guid userId, Guid assetId, bool canViewAgents, bool canSeeSharedUsage, CancellationToken cancellationToken)
    {
        var checks = _checks ?? throw new InvalidOperationException("The vault check queue is not registered.");
        var asset = await FindVaultCheckAssetAsync(tenantId, userId, assetId, canViewAgents, canSeeSharedUsage, cancellationToken).ConfigureAwait(false);
        return await checks.LatestAsync(tenantId, asset.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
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
    /// 1. Find the asset FIRST (FindVisibleAssetAsync): a Credential asset of the tenant whose target type is Browser, Relational or Mailbox (SE-A08); a project asset needs project reach. Any miss is the same 404, so a 403 never tells a missing asset from a present one. Then agents.view is required (and, for a shared asset, a managing permission) or 403 FORBIDDEN.
    /// 2. Read the usage by pair (connections with an Active or Draft revision; live links with an Approved or Pending revision) and the last write marker; map the asset to its kind label and scope.
    /// 3. SE-P08: a link of a project the caller cannot reach shows the project name "Another project" (one row per connection after the masking); a reachable project and a link with no project keep their name.
    /// </remarks>
    public async Task<LoginUsageView> GetUsageAsync(Guid tenantId, Guid userId, Guid assetId, bool canViewAgents, bool canSeeSharedUsage, CancellationToken cancellationToken)
    {
        var usageReader = _usage ?? throw new InvalidOperationException("The usage reader is not registered.");
        var asset = await FindVisibleAssetAsync(tenantId, userId, assetId, canViewAgents, canSeeSharedUsage, cancellationToken).ConfigureAwait(false);
        var usage = await usageReader.ReadAsync(tenantId, asset.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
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

    /// <summary>Finds the asset as the usage route does, and for the vault-check routes also requires the asset's pair to belong to it (SE-R3-02).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="assetId">The asset.</param>
    /// <param name="canViewAgents">Whether the caller holds agents.view.</param>
    /// <param name="canSeeSharedUsage">Whether the caller holds a managing permission or is a tenant Admin.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The asset row.</returns>
    /// <exception cref="CredentialLoginException">The usage route's 404 and 403, and the same 404 when the pair was registered for a different project (SE-R3-02).</exception>
    /// <remarks>Steps: find the visible asset (404, then 403); read the pair's registration and require its project to be null or the asset's project (the idea of LinkPairProvenanceRule), so a project-A asset pointing at project B's registered pair never reads or queues a check on it; a mismatch is the same 404 as any miss.</remarks>
    private async Task<CredentialAssetRow> FindVaultCheckAssetAsync(Guid tenantId, Guid userId, Guid assetId, bool canViewAgents, bool canSeeSharedUsage, CancellationToken cancellationToken)
    {
        var asset = await FindVisibleAssetAsync(tenantId, userId, assetId, canViewAgents, canSeeSharedUsage, cancellationToken).ConfigureAwait(false);
        if (!await PairBelongsToAssetAsync(tenantId, asset, cancellationToken).ConfigureAwait(false))
        {
            throw NotFound();
        }

        return asset;
    }

    /// <summary>Tells whether the asset's pair was registered for no project or for the asset's own project (SE-R3-02).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="asset">The asset row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the pair's registered ProjectId is null or equals the asset's ProjectId.</returns>
    /// <remarks>Steps: read security.TenantCredentialScopes through the scopes port (tenant-filtered); a pair with no row or a null project passes; otherwise the project must equal the asset's.</remarks>
    private async Task<bool> PairBelongsToAssetAsync(Guid tenantId, CredentialAssetRow asset, CancellationToken cancellationToken)
    {
        var registration = await _scopes.FindRegistrationAsync(tenantId, asset.TargetType, asset.ScopeName, cancellationToken).ConfigureAwait(false);
        return registration.ProjectId is not { } registered || registered == asset.ProjectId;
    }

    /// <summary>Finds a Credential asset the caller may see: the usage route's visibility rules, shared by the usage and vault-check routes.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="assetId">The asset.</param>
    /// <param name="canViewAgents">Whether the caller holds agents.view.</param>
    /// <param name="canSeeSharedUsage">Whether the caller holds a managing permission or is a tenant Admin.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The asset row.</returns>
    /// <exception cref="CredentialLoginException">404 NOT_FOUND for every miss (checked first), then 403 FORBIDDEN.</exception>
    /// <remarks>Steps: find the Credential asset of the tenant with a login target type; a project asset needs project reach; any miss is the same 404; then agents.view (and, for a shared asset, a managing permission) or 403.</remarks>
    private async Task<CredentialAssetRow> FindVisibleAssetAsync(Guid tenantId, Guid userId, Guid assetId, bool canViewAgents, bool canSeeSharedUsage, CancellationToken cancellationToken)
    {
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

        return asset!;
    }

    /// <summary>Queues a vault check for a just-created login; a failure is logged by type and never fails the create.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="target">The target type.</param>
    /// <param name="scope">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task QueueCheckQuietlyAsync(Guid tenantId, Guid userId, string target, string scope, CancellationToken cancellationToken)
    {
        if (_checks is null)
        {
            return;
        }

        try
        {
            await _checks.QueueAsync(tenantId, userId, target, scope, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The vault check for a new login could not be queued ({FailureType}); the login stands.", ex.GetType().Name);
        }
    }

    /// <summary>Writes the REQUIRED Granted record; a failure means nothing is created.</summary>
    /// <param name="action">Created or VaultCheckRequested.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="target">The target type.</param>
    /// <param name="scope">The scope name.</param>
    /// <param name="assetId">The asset id when known.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="projectId">The project, when the login is a project login.</param>
    /// <param name="kind">The kind of the login.</param>
    /// <remarks>Steps: append the Granted record with required = true. A failure PROPAGATES UNCHANGED (nothing has been created yet); the host's audited-endpoint pipeline turns the audit write failure into 503 and queues its own Error row.</remarks>
    private Task GrantAsync(LoginAuditAction action, Guid tenantId, string target, string scope, Guid? assetId, CancellationToken cancellationToken, Guid? projectId = null, string? kind = null) =>
        _audit.RecordAsync(new LoginAuditEvent(action, LoginAuditOutcome.Granted, null, tenantId, target, scope, assetId, null, projectId, kind), required: true, cancellationToken);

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
        throw new CredentialLoginException("LOGIN_RATE_LIMITED", 429, "Too many logins were created recently. Wait a few minutes and try again.") { AuditWritten = true };
    }

    /// <summary>Writes a best-effort Denied record for a refusal and returns the exception to throw.</summary>
    /// <param name="action">Created or VaultCheckRequested.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller (counted against the refused-attempt budget).</param>
    /// <param name="exception">The refusal.</param>
    /// <param name="target">The target type when known.</param>
    /// <param name="scope">The scope name when known.</param>
    /// <param name="assetId">The asset id when known.</param>
    /// <param name="activeConnectionCount">Unused (kept null).</param>
    /// <param name="projectId">The project, when known.</param>
    /// <param name="kind">The kind, when known.</param>
    /// <returns>The same exception, marked as audited.</returns>
    private async Task<CredentialLoginException> RefuseAsync(
        LoginAuditAction action, Guid tenantId, Guid userId, CredentialLoginException exception, string? target, string? scope, Guid? assetId, int? activeConnectionCount = null, Guid? projectId = null, string? kind = null)
    {
        _limiter.RecordRefusal(userId);
        await WriteBestEffortAsync(new LoginAuditEvent(action, LoginAuditOutcome.Denied, exception.Code, tenantId, target, scope, assetId, activeConnectionCount, projectId, kind)).ConfigureAwait(false);
        exception.AuditWritten = true;
        return exception;
    }

    /// <summary>Writes a best-effort Error record for a failure after the Granted record.</summary>
    /// <param name="action">Created or VaultCheckRequested.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="reason">The fixed reason code.</param>
    /// <param name="target">The target type.</param>
    /// <param name="scope">The scope name.</param>
    /// <param name="assetId">The asset id when known.</param>
    /// <param name="activeConnectionCount">Unused (kept null).</param>
    /// <param name="projectId">The project, when known.</param>
    /// <param name="kind">The kind, when known.</param>
    private Task FailAsync(LoginAuditAction action, Guid tenantId, string reason, string target, string scope, Guid? assetId, int? activeConnectionCount = null, Guid? projectId = null, string? kind = null) =>
        WriteBestEffortAsync(new LoginAuditEvent(action, LoginAuditOutcome.Error, reason, tenantId, target, scope, assetId, activeConnectionCount, projectId, kind));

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

    /// <summary>The 403 for a caller who does not administer the project a login is created for.</summary>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException ProjectAdminRequired() =>
        new("PROJECT_ADMIN_REQUIRED", 403, "Only a project admin of this project (or an administrator) can add a login for it.");

    /// <summary>The 429 for a rate-limit hit.</summary>
    /// <returns>The refusal.</returns>
    private static CredentialLoginException RateLimited() =>
        new("LOGIN_RATE_LIMITED", 429, "Too many logins were created recently. Wait a few minutes and try again.");
}
