// File: VaultPathGuard.cs
// Structural check of a Vault path read back from a database row, applied before the Gateway DELETES the secret at that
// path (the old path after a prefix change). A row's VaultPath column is data an attacker with database write access could
// have altered; deleting through a tampered path could destroy another tenant's or another application's secret. The guard
// accepts only a path that still has the exact shape BuildPath produces for the row's own tenant, project and provider.

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>Validates a stored Vault path against the identity of the row that holds it.</summary>
public static class VaultPathGuard
{
    /// <summary>Checks that a stored path is safe to delete for the given row identity.</summary>
    /// <param name="storedPath">The VaultPath column value.</param>
    /// <param name="tenantId">The row's tenant.</param>
    /// <param name="projectId">The row's project, or null for a tenant default.</param>
    /// <param name="providerId">The row's provider.</param>
    /// <param name="allowedPrefixes">The configured current prefix plus the configured previous prefixes (KV v2 data paths).</param>
    /// <returns>True when the path is exactly an allowed prefix plus the row's own shape, with no traversal or smuggling characters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse empty paths, a leading slash, backslashes, "..", "?", "#" and encoded slash or dot (%2F, %2E, any case).
    /// 2. Require a "/data/" segment (the KV v2 data mount).
    /// 3. Require the path to END with /tenants/{tenant}/projects/{project or default}/{escaped provider}, built from the row's own columns.
    /// 4. Require everything before that suffix to equal one of the allowed prefixes (trimmed of slashes), so a tampered row cannot aim
    ///    the delete, made with the platform's Vault token, at another mount or another application's path.
    /// </remarks>
    public static bool IsSafeToDelete(string? storedPath, Guid tenantId, Guid? projectId, string providerId, IEnumerable<string> allowedPrefixes)
    {
        if (string.IsNullOrWhiteSpace(storedPath) || storedPath.StartsWith('/') || storedPath.Contains('\\')
            || storedPath.Contains("..", StringComparison.Ordinal) || storedPath.Contains('?') || storedPath.Contains('#')
            || storedPath.Contains("%2F", StringComparison.OrdinalIgnoreCase) || storedPath.Contains("%2E", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!storedPath.Contains("/data/", StringComparison.Ordinal))
        {
            return false;
        }

        var suffix = $"/tenants/{tenantId:D}/projects/{(projectId.HasValue ? projectId.Value.ToString("D") : "default")}/{Uri.EscapeDataString(providerId)}";
        if (!storedPath.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        var head = storedPath[..^suffix.Length];
        return allowedPrefixes.Any(p => string.Equals(p.Trim('/'), head, StringComparison.Ordinal));
    }
}
