// File: ISecureTextAssetCheck.cs
// The port the template service uses to refuse an unknown or wrongly pointed Credential asset BEFORE it creates anything (build-starter-agents phase 2). It adds no new credential
// handling: Infrastructure answers it with the very check the tool store runs when a browser tool with a fixed secureTextRef is saved or published (the asset must exist in the
// tool's project or the shared assets, be a Credential asset, and point at the credential pair of the connection's active revision). It takes and returns names and codes only;
// it never reads or returns a secret value, and the asset name is never logged by its callers.

namespace AgentPlatform.AgentCatalog.Application.Templates;

/// <summary>Checks that a Credential asset can be used by a secure browser tool over a connection.</summary>
public interface ISecureTextAssetCheck
{
    /// <summary>Checks the asset against the connection's credential pair, in the caller's tenant and the tool's project.</summary>
    /// <param name="tenantId">The caller's tenant (from the validated caller).</param>
    /// <param name="projectId">The project the new tools will belong to, or null for tenant-wide tools (then only shared assets are reachable).</param>
    /// <param name="assetName">The Credential asset NAME (never a value).</param>
    /// <param name="connectionId">The browser connection the tool will pin.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Null when the asset is usable; else SECURE_TEXT_ASSET_NOT_FOUND (missing, another project's, or not a Credential asset) or SECURE_TEXT_SCOPE_MISMATCH.</returns>
    Task<string?> CheckAsync(Guid tenantId, Guid? projectId, string assetName, Guid connectionId, CancellationToken cancellationToken);
}
