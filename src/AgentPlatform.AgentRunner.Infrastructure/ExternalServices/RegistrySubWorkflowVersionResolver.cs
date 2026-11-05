// File: RegistrySubWorkflowVersionResolver.cs
// The real ISubWorkflowVersionResolver: a narrow, read-only, parameterized query against
// registry.WorkflowPromotions joined to registry.WorkflowDefinitions. It follows the same
// "read another component's table read-only when its own port does not expose what is needed"
// precedent RegistryWorkflowGraphSource documents (the Registry exposes no "promoted version id
// for a workflow" reader to the Runner).
//
// TENANT SCOPING (OWASP A01): the join on wd.TenantId = @TenantId means a workflow id belonging to
// another tenant simply resolves to "nothing promoted" - the caller cannot distinguish "does not
// exist" from "not yours", so a graph author cannot probe other tenants' workflow ids.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>Reads the promoted version id for a (tenant, workflow, served environment) triple straight from the Registry's tables.</summary>
public sealed class RegistrySubWorkflowVersionResolver : ISubWorkflowVersionResolver
{
    private readonly string _registryConnectionString;
    private readonly string _environment;
    private readonly ILogger<RegistrySubWorkflowVersionResolver> _logger;

    /// <summary>Creates the resolver over a registry connection string and the runner's served environment.</summary>
    /// <param name="registryConnectionString">Connection to the database holding the registry schema.</param>
    /// <param name="options">Supplies <see cref="AgentRunnerOptions.ServedEnvironment"/>.</param>
    /// <param name="logger">Structured logger.</param>
    public RegistrySubWorkflowVersionResolver(string registryConnectionString, IOptions<AgentRunnerOptions> options, ILogger<RegistrySubWorkflowVersionResolver> logger)
    {
        _registryConnectionString = registryConnectionString;
        _environment = options.Value.ServedEnvironment;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Guid?> ResolvePromotedVersionAsync(Guid tenantId, Guid callerWorkflowId, Guid targetWorkflowId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_registryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT wp.PromotedVersionId " +
            "FROM registry.WorkflowPromotions wp " +
            "JOIN registry.WorkflowDefinitions wd ON wp.WorkflowId = wd.WorkflowId " +
            "JOIN registry.WorkflowDefinitions caller ON caller.WorkflowId = @CallerWorkflowId AND caller.TenantId = wd.TenantId " +
            "WHERE wp.WorkflowId = @WorkflowId AND wp.Environment = @Environment AND wd.TenantId = @TenantId " +
            "AND wd.DeletedAt IS NULL AND caller.DeletedAt IS NULL " +
            "AND (wd.ProjectId = caller.ProjectId OR (wd.ProjectId IS NULL AND caller.ProjectId IS NULL));";
        command.Parameters.AddWithValue("@WorkflowId", targetWorkflowId);
        command.Parameters.AddWithValue("@CallerWorkflowId", callerWorkflowId);
        command.Parameters.AddWithValue("@Environment", _environment);
        command.Parameters.AddWithValue("@TenantId", tenantId);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (result is Guid promotedVersionId)
        {
            _logger.LogInformation("Resolved sub-workflow {WorkflowId} to promoted version {VersionId} in {Environment}.", targetWorkflowId, promotedVersionId, _environment);
            return promotedVersionId;
        }

        _logger.LogWarning("Sub-workflow {WorkflowId} has no promoted version in {Environment} for tenant {TenantId} (or does not exist / belongs to another tenant).", targetWorkflowId, _environment, tenantId);
        return null;
    }
}
