// File: ProjectLinkAdapters.cs
// The Api-layer adapters of project connection links (build-project-connections A3) over components the Gateway Api already references:
//   * PolicyBackedProjectLinkAccess   IProjectLinkProjectAccess over the ONE IProjectAccessPolicy (a second membership check is never written here).
//   * LoginVaultBackedLinkLoginStore  IProjectLinkLoginStore: whether a login can be added here. Revision 3 (logins come only from the vault): adding a login writes nothing to the vault, so it is always true;
//                                     the caller's permissions decide.
//   * ProjectLinkAuditAdapter         IProjectLinkAudit over the audited-endpoint pipeline: Describe puts the closed attribute facts on the request's audit record (so the Granted row and
//                                     every Denied row carry them) and RequireAsync writes the REQUIRED Granted record before the change (a failure propagates and the host answers 503).
// None of them reads or returns a username, password, vault path or secret name.

using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.ProjectsService.Application.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Answers project reach and administration for the link service through the single project-access policy.</summary>
public sealed class PolicyBackedProjectLinkAccess : IProjectLinkProjectAccess
{
    private readonly IProjectAccessPolicy _policy;

    /// <summary>Creates the adapter.</summary>
    /// <param name="policy">The single project-access policy.</param>
    public PolicyBackedProjectLinkAccess(IProjectAccessPolicy policy) => _policy = policy;

    /// <inheritdoc/>
    public Task<bool> CanAccessAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        _policy.CanAccessProjectAsync(tenantId, userId, projectId, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> CanAdministerAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        _policy.CanAdministerProjectAsync(tenantId, userId, projectId, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        _policy.IsTenantAdministratorAsync(tenantId, userId, cancellationToken);
}

/// <summary>Tells the link service that a login can be added (revision 3: adding one creates a pointer and writes nothing to the vault, so no login store is needed).</summary>
public sealed class LoginVaultBackedLinkLoginStore : IProjectLinkLoginStore
{
    /// <summary>Creates the adapter.</summary>
    /// <param name="services">The service provider (unused; kept so the registration is unchanged).</param>
    public LoginVaultBackedLinkLoginStore(IServiceProvider services)
    {
    }

    /// <inheritdoc/>
    public bool CanStore => true;
}

/// <summary>Writes the link audit facts and the REQUIRED Granted record through the audited-endpoint pipeline.</summary>
public sealed class ProjectLinkAuditAdapter : IProjectLinkAudit
{
    private readonly IHttpContextAccessor _http;

    /// <summary>Creates the adapter.</summary>
    /// <param name="http">The current request.</param>
    public ProjectLinkAuditAdapter(IHttpContextAccessor http) => _http = http;

    /// <inheritdoc/>
    /// <remarks>Steps: for every non-null field set the declared attribute fact (projectId is the typed column); fields already set by an earlier call stay unless the new value is not null.</remarks>
    public void Describe(ProjectLinkAuditFacts facts)
    {
        if (_http.HttpContext is not { } http)
        {
            return;
        }

        var target = http.AuditFacts();
        void Put(string name, object? value)
        {
            if (value is not null)
            {
                target.Set(name, value);
            }
        }

        Put("linkId", facts.LinkId);
        Put("revisionId", facts.RevisionId);
        Put("connectionId", facts.ConnectionId);
        Put("projectId", facts.ProjectId);
        Put("assetId", facts.AssetId);
        Put("targetType", facts.TargetType);
        Put("scopeName", facts.ScopeName);
        Put("dataScope", facts.DataScope);
        Put("operationCount", facts.OperationCount);
        Put("selfApproved", facts.SelfApproved is true ? true : null);
        Put("changeKind", facts.ChangeKind);
        Put("jobId", facts.JobId);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: ask the pipeline to write the declared event as Granted from the facts collected so far; a failure propagates (nothing is applied; the capture filter answers 503).</remarks>
    public Task RequireAsync(CancellationToken cancellationToken) =>
        (_http.HttpContext ?? throw new InvalidOperationException("The link audit needs an HTTP request.")).RequireAuditAsync(cancellationToken);
}
