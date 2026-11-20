// File: IAssetSecretBindingAudit.cs
// The Runner's port for auditing a SECRET asset bound into a run (build-platform-audit, review finding PA-F04; threat note T5 "secret reads (asset
// secrets)" is a REQUIRED write). The asset lookup (SqlAssetValueSource, inside ResolveAssetsActivity) calls it for every secret Text asset it is about
// to hand to the run, BEFORE the value leaves the lookup: when the record cannot be written the call throws, the lookup fails, the activity fails and
// the run ends without the value ever reaching a node (fail closed), the same rule as runner.connector.secret-delivered.
// What is recorded: tenant, run and asset id. Never the value, never the asset name.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>One secret asset about to be bound into a run.</summary>
/// <param name="TenantId">The run's tenant (from the loaded workflow).</param>
/// <param name="RunId">The run (the top-level run id; null only when the lookup runs outside a run).</param>
/// <param name="AssetId">The asset's id (never its name or value).</param>
public sealed record AssetSecretBinding(Guid TenantId, Guid? RunId, Guid AssetId);

/// <summary>Writes the required audit record of a secret asset binding.</summary>
public interface IAssetSecretBindingAudit
{
    /// <summary>Writes runner.asset.secret-bound for one binding. Throws when the record could not be written (the value must then not be delivered).</summary>
    /// <param name="binding">The binding.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes once the record is committed.</returns>
    Task RecordBoundAsync(AssetSecretBinding binding, CancellationToken cancellationToken = default);
}
