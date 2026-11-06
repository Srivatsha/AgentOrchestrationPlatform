// File: EfPromotedWorkflowVersionResolver.cs
// The concrete IPromotedWorkflowVersionResolver, and the one class in this component that touches
// AgentPlatform.WorkflowRegistry.* directly - per this chunk's dispatch brief ("reference its
// real IWorkflowDefinitionStore/IPromotionService, don't reimplement").
//
// Two real reads compose this method, for a reason worth being explicit about:
//
// 1. The AUTHORITATIVE promotion check is the real
//    AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowVersionReader.
//    GetPromotedGraphAsync - this is the Registry's own, already-Approved logic for "is there a
//    promoted version for this (workflow, environment) pair," including its own tenant isolation
//    (WorkflowRegistryDbContext's global query filter, resolved from the SAME ambient
//    ITenantContextAccessor this Gateway's own composition root registers once and shares with
//    the Registry's DI registration - see Infrastructure/DependencyInjection/
//    WebApiGatewayServiceCollectionExtensions.cs). This component does not re-derive that
//    decision from raw SQL.
//
// 2. GetPromotedGraphAsync's return type (WorkflowGraphDocument) carries no WorkflowVersionId -
//    it is pure graph structure (see AgentPlatform.WorkflowRegistry.Domain.Entities.
//    WorkflowGraphDocument's own file header). But execution.RunHistory.WorkflowVersionId is a
//    NOT NULL foreign key this component must populate. A second, narrow, READ-ONLY query
//    against registry.WorkflowPromotions (a table this component does not own) supplies just that
//    id - the same "a component may read another component's table read-only, but never write to
//    it" pattern build-credential-broker's own, already-Approved
//    CredentialScopeDeclarationRecord/reader already established for registry.
//    CredentialScopeDeclarations. Plain parameterized ADO.NET is used here rather than a second
//    EF Core model, since this is exactly one narrow, single-purpose SELECT - standing up a whole
//    second DbContext (with its own tenant-filter wiring) just for one read-only column lookup
//    would be more machinery, not less, for the same result.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using RegistryExceptions = AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using RegistryValueObjects = AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>The real <see cref="IPromotedWorkflowVersionResolver"/> implementation.</summary>
public sealed class EfPromotedWorkflowVersionResolver : IPromotedWorkflowVersionResolver
{
    /// <summary>The real, already-Approved Workflow Registry read port - the authoritative promotion check.</summary>
    private readonly AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowVersionReader _versionReader;
    /// <summary>Connection string to the same physical database the Registry's own DbContext uses, for the narrow read-only <c>registry.WorkflowPromotions</c> lookup this file's header describes.</summary>
    private readonly string _registryConnectionString;
    /// <summary>Structured logger for promotion-check outcomes.</summary>
    private readonly ILogger<EfPromotedWorkflowVersionResolver> _logger;

    /// <summary>Creates the resolver over the real Registry reader and the shared database's connection string.</summary>
    /// <param name="versionReader">The real, already-Approved Workflow Registry read port.</param>
    /// <param name="registryConnectionString">The connection string to the same physical database
    /// the Registry's own <c>WorkflowRegistryDbContext</c> uses - this component reads
    /// <c>registry.WorkflowPromotions</c> read-only through it, per this file's own header.</param>
    /// <param name="logger">Structured logger for promotion-check outcomes.</param>
    public EfPromotedWorkflowVersionResolver(
        AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowVersionReader versionReader,
        string registryConnectionString,
        ILogger<EfPromotedWorkflowVersionResolver> logger)
    {
        _versionReader = versionReader;
        _registryConnectionString = registryConnectionString;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Call the real IWorkflowVersionReader.GetPromotedGraphAsync as the authoritative
    ///    promotion check - a WorkflowNotFoundException or PromotedGraphNotFoundException from
    ///    the Registry both collapse to this component's own WorkflowNotPromotedException, since
    ///    from this caller's perspective both mean "nothing is promoted here right now."
    /// 2. On success, read the promoted version id from registry.WorkflowPromotions directly (a
    ///    narrow, read-only query - see this file's header for why GetPromotedGraphAsync alone
    ///    cannot supply this id).
    /// </remarks>
    public async Task<WorkflowVersionId> ResolvePromotedVersionAsync(WorkflowId workflowId, EnvironmentName environment, CancellationToken cancellationToken = default)
    {
        var registryWorkflowId = new RegistryValueObjects.WorkflowId(workflowId.Value);
        var registryEnvironment = new RegistryValueObjects.EnvironmentName(environment.Value);

        try
        {
            await _versionReader.GetPromotedGraphAsync(registryWorkflowId, registryEnvironment).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is RegistryExceptions.WorkflowNotFoundException or RegistryExceptions.PromotedGraphNotFoundException)
        {
            _logger.LogInformation(
                "Workflow {WorkflowId} has no version promoted to environment {Environment}: {Reason}.",
                workflowId, environment, ex.GetType().Name);
            throw new WorkflowNotPromotedException(workflowId.ToString(), environment.ToString());
        }

        await using var connection = new SqlConnection(_registryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT wp.PromotedVersionId FROM registry.WorkflowPromotions wp " +
            "JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wp.WorkflowId " +
            "WHERE wp.WorkflowId = @WorkflowId AND wp.Environment = @Environment AND wd.DeletedAt IS NULL;";
        command.Parameters.AddWithValue("@WorkflowId", workflowId.Value);
        command.Parameters.AddWithValue("@Environment", environment.Value);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is not Guid promotedVersionId)
        {
            // The Registry's own GetPromotedGraphAsync just confirmed a promotion exists, so
            // reaching here would mean the two reads disagree (a race between this call and a
            // concurrent rollback, vanishingly unlikely but not impossible) - treated the same as
            // "not promoted," since that is the safe, fail-closed outcome for a run about to be
            // dispatched against a version that may no longer be live.
            throw new WorkflowNotPromotedException(workflowId.ToString(), environment.ToString());
        }

        return new WorkflowVersionId(promotedVersionId);
    }
}
