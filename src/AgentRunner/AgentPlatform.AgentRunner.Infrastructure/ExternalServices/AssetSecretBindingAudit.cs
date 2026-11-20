// File: AssetSecretBindingAudit.cs
// The Runner's audit of a SECRET asset bound into a run (build-platform-audit, review finding PA-F04): the event type runner.asset.secret-bound and the
// IAssetSecretBindingAudit implementation over IAuditWriter, mirroring runner.connector.secret-delivered.
//
// The event (category "assets"): TenantId and RunId as typed columns, Outcome Granted (the value is about to be handed over), attribute assetId. NO value,
// no asset name. The caller is the Runner's registered service client ("agent-runner" by ServiceAuth:ClientId) acting for the run's tenant, built
// explicitly with AuditCallerContextBuilder because the Runner is a worker with no HTTP request. REQUIRED: a failed append propagates, so SqlAssetValueSource
// returns no value and the run ends without it (fail closed). NodeId stays empty: the binding is one run-level snapshot taken before any node runs.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;

using Microsoft.Extensions.Options;

/// <summary>The event type of a secret asset binding.</summary>
public sealed class AssetSecretBindingAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category.</summary>
    public const string Category = "assets";

    /// <summary>A secret asset was bound into a run (required write, before the value is handed over).</summary>
    public const string SecretBound = "runner.asset.secret-bound";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(SecretBound, Category, AuditAttributeSpec.Identifier("assetId", loggable: true)),
    };
}

/// <summary>Writes runner.asset.secret-bound through the shared audit writer.</summary>
public sealed class AssetSecretBindingAudit : IAssetSecretBindingAudit
{
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;

    /// <summary>Creates the helper.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context (no HTTP request exists in the worker).</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    public AssetSecretBindingAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the explicit caller context: the Runner's service client for the run's tenant, correlated by run id.
    /// 2. Append the Granted event with the tenant, the run and the asset id. A failure propagates (required write).
    /// </remarks>
    public Task RecordBoundAsync(AssetSecretBinding binding, CancellationToken cancellationToken = default) =>
        _writer.AppendAsync(
            new AuditEvent
            {
                Category = AssetSecretBindingAuditEventTypes.Category,
                EventType = AssetSecretBindingAuditEventTypes.SecretBound,
                Outcome = AuditOutcome.Granted,
                TenantId = binding.TenantId,
                RunId = binding.RunId,
                Caller = _contexts.ForService(_clientId, binding.TenantId, binding.RunId?.ToString("D")),
                Attributes = new Dictionary<string, object?> { ["assetId"] = binding.AssetId },
            },
            cancellationToken);
}
