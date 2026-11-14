// File: VaultHttpProviderKeyVault.cs
// HONEST VERIFICATION NOTE (same pattern as build-credential-broker's VaultHttpSecretBackend): this adapter
// targets the shape of HashiCorp Vault's KV v2 HTTP API (write: POST v1/{mount}/data/{path} with
// {"data":{"api_key":...}}; read: GET the same path; delete all versions: DELETE v1/{mount}/metadata/{path},
// header X-Vault-Token). No Vault server is reachable from the development machine, so it is verified ONLY
// by unit tests against a mocked HttpMessageHandler. It has NOT been integration-tested against a live Vault.
//
// This replaces the old platform-wide VaultHttpProviderKeySecretStore (one key per provider for the whole
// platform). The secret now lives at {prefix}/tenants/{tenantId}/projects/{projectId or "default"}/{providerId},
// and the database row keeps only metadata and that path. Vault is used when LlmGateway:Vault:Address is set.
//
// Provider keys deliberately bypass the Credential Broker lease API: the Broker issues run-scoped leases tied
// to execution.RunHistory, the wrong shape for a tenant- or project-level provider key.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>Writes, reads and deletes provider keys in a Vault KV v2 mount.</summary>
public interface IProviderKeyVault
{
    /// <summary>Builds the Vault path for one key slot.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project, or null for the tenant default.</param>
    /// <param name="providerId">The provider id.</param>
    /// <returns>The path under the configured prefix.</returns>
    string BuildPath(Guid tenantId, Guid? projectId, string providerId);

    /// <summary>The KV v2 data prefixes a stored path may sit under to be deleted: the current prefix plus the configured previous ones.</summary>
    IReadOnlyCollection<string> DeletablePathPrefixes { get; }

    /// <summary>Stores a key at a path.</summary>
    /// <param name="path">A path from <see cref="BuildPath"/>.</param>
    /// <param name="apiKey">The plaintext key.</param>
    /// <param name="ct">Cancellation.</param>
    Task WriteAsync(string path, string apiKey, CancellationToken ct);

    /// <summary>Reads a key from a path.</summary>
    /// <param name="path">The path recorded on the row.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The key, or null when Vault has no secret there.</returns>
    Task<string?> ReadAsync(string path, CancellationToken ct);

    /// <summary>Deletes the secret (all versions) at a path.</summary>
    /// <param name="path">The path recorded on the row.</param>
    /// <param name="ct">Cancellation.</param>
    Task DeleteAsync(string path, CancellationToken ct);
}

/// <summary>The Vault KV v2 HTTP implementation of <see cref="IProviderKeyVault"/>.</summary>
public sealed class VaultHttpProviderKeyVault : IProviderKeyVault
{
    private readonly HttpClient _httpClient;
    private readonly string _secretPathPrefix;
    private readonly IReadOnlyCollection<string> _deletablePrefixes;
    private readonly ILogger<VaultHttpProviderKeyVault> _logger;

    /// <summary>Creates the client.</summary>
    /// <param name="httpClient">A client with BaseAddress and X-Vault-Token set.</param>
    /// <param name="secretPathPrefix">The KV v2 data prefix, for example secret/data/llm-gateway.</param>
    /// <param name="logger">Logs failures without secret values.</param>
    /// <param name="previousPathPrefixes">Earlier prefixes whose secrets may still be deleted after a prefix change (LlmGateway:Vault:PreviousSecretPathPrefixes).</param>
    /// <remarks>
    /// Steps:
    /// 1. Trim the prefix and validate it is a KV v2 data path (see <see cref="ValidatePathPrefix"/>); a wrong prefix would
    ///    make delete address the wrong endpoint and leave secrets behind.
    /// 2. Validate every previous prefix the same way and build the deletable set (current plus previous).
    /// 3. Keep the client, prefix and logger.
    /// </remarks>
    public VaultHttpProviderKeyVault(HttpClient httpClient, string secretPathPrefix, ILogger<VaultHttpProviderKeyVault> logger, IEnumerable<string>? previousPathPrefixes = null)
    {
        _secretPathPrefix = ValidatePathPrefix(secretPathPrefix);
        _deletablePrefixes = new[] { _secretPathPrefix }
            .Concat((previousPathPrefixes ?? Array.Empty<string>()).Select(ValidatePathPrefix))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>Validates and normalizes the configured KV v2 data prefix.</summary>
    /// <param name="secretPathPrefix">The configured prefix.</param>
    /// <returns>The prefix without surrounding slashes.</returns>
    /// <exception cref="InvalidOperationException">The prefix has no /data/ segment (value-free message).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Trim slashes.
    /// 2. Require a "/data/" segment (mount/data/path) or a trailing "/data": KV v2 deletes go to the metadata path derived from it.
    /// 3. Otherwise fail with a message that names the setting, never a value.
    /// </remarks>
    public static string ValidatePathPrefix(string secretPathPrefix)
    {
        var trimmed = (secretPathPrefix ?? string.Empty).Trim('/');
        if (!(trimmed + "/").Contains("/data/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "LlmGateway:Vault:SecretPathPrefix must be a KV v2 data path containing a /data/ segment (for example mount/data/name).");
        }

        return trimmed;
    }

    /// <inheritdoc/>
    public IReadOnlyCollection<string> DeletablePathPrefixes => _deletablePrefixes;

    /// <inheritdoc/>
    public string BuildPath(Guid tenantId, Guid? projectId, string providerId) =>
        $"{_secretPathPrefix}/tenants/{tenantId:D}/projects/{(projectId.HasValue ? projectId.Value.ToString("D") : "default")}/{Uri.EscapeDataString(providerId)}";

    /// <inheritdoc/>
    public async Task WriteAsync(string path, string apiKey, CancellationToken ct)
    {
        using var response = await SendAsync(() => _httpClient.PostAsJsonAsync($"v1/{path}", new VaultWrite(new VaultSecretFields(apiKey)), ct), "write", ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    /// <inheritdoc/>
    public async Task<string?> ReadAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(() => _httpClient.GetAsync($"v1/{path}", ct), "read", ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<VaultRead>(cancellationToken: ct).ConfigureAwait(false);
        var apiKey = body?.Data?.Data?.ApiKey;
        return string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. KV v2 deletes every version through the metadata endpoint, so the FIRST "/data/" segment (the mount's own) becomes
    ///    "/metadata/"; later "/data/" segments belong to the secret's name (for example prefix kv/data/app/data/x) and stay.
    ///    A path with no "/data/" segment is refused before any request is sent.
    /// 2. A missing secret (404) counts as deleted.
    /// </remarks>
    public async Task DeleteAsync(string path, CancellationToken ct)
    {
        const string dataSegment = "/data/";
        var at = path.IndexOf(dataSegment, StringComparison.Ordinal);
        if (at < 0)
        {
            throw new InvalidOperationException("The Vault path has no /data/ segment; refusing to build a metadata path from it.");
        }

        var metadataPath = string.Concat(path.AsSpan(0, at), "/metadata/", path.AsSpan(at + dataSegment.Length));
        using var response = await SendAsync(() => _httpClient.DeleteAsync($"v1/{metadataPath}", ct), "delete", ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    /// <summary>Runs one Vault request and logs a transport failure without any secret.</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send, string operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            return await send().ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Vault provider-key {Operation} failed.", operation);
            throw;
        }
    }

    private sealed record VaultWrite([property: JsonPropertyName("data")] VaultSecretFields Data);

    private sealed record VaultSecretFields([property: JsonPropertyName("api_key")] string? ApiKey);

    private sealed record VaultRead([property: JsonPropertyName("data")] VaultReadOuter? Data);

    private sealed record VaultReadOuter([property: JsonPropertyName("data")] VaultSecretFields? Data);
}
