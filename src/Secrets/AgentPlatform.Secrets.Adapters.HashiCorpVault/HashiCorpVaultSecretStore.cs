// File: HashiCorpVaultSecretStore.cs
// HashiCorp Vault adapter over plain HttpClient (no SDK): KV v2 reads (/v1/<mount>/data/<prefix>/<name>[?version=N]), the version list
// (/v1/<mount>/metadata/...), and the optional dynamic lease capability (ISecretLeaseStore: /v1/<lease mount>/creds/<role> and
// /v1/sys/leases/revoke) that the Credential Broker uses. This is the only code that knows Vault's REST shape.
//
// Auth: Kubernetes (service account JWT read from a file), AppRole (the secret id read from a mounted FILE), or a static token ONLY in
// Development. The client token is cached until shortly before its lease ends and re-acquired by logging in again on a 403 (expired or
// revoked token) - once per request. TLS validation is the platform default and there is no insecure-skip option.
// The secret is stored as the KV key "value". A KV key ring stores the shared JSON ring format in that one key.
// No exception or log line carries a path, a name beyond the logical one, a token or a value.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Adapters.HashiCorpVault;

/// <summary>HashiCorp Vault KV v2 secret store with optional dynamic lease support.</summary>
public sealed class HashiCorpVaultSecretStore : ISecretStore, ISecretLeaseStore, ISecretExistenceStore, ISecretRoleExistenceStore
{
    private readonly HttpClient _http;
    private readonly HashiCorpVaultOptions _options;
    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;
    private readonly bool _staticToken;
    private readonly string _basePath;
    private readonly string _metadataPath; // SE-R3-05: built once from the validated Mount and PathPrefix, never by rewriting _basePath.
    private readonly SemaphoreSlim _loginGate = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenValidUntil = DateTimeOffset.MinValue;

    /// <summary>Creates the store.</summary>
    /// <param name="http">An HttpClient without credentials; this class sets the base address.</param>
    /// <param name="options">The adapter settings.</param>
    /// <param name="isDevelopment">Whether the host environment is Development (a static token is accepted only then).</param>
    /// <param name="time">The clock.</param>
    /// <param name="timeout">The per-request timeout.</param>
    /// <exception cref="SecretConfigurationException">Insecure address, a static token outside Development, an unknown auth method or an unsafe path segment.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Require a secure address; set it as the base address.
    /// 2. Validate the auth method: Token only in Development; Kubernetes needs Role; AppRole needs RoleId and SecretIdPath.
    /// 3. Validate the mount and path prefix segments (no traversal).
    /// </remarks>
    public HashiCorpVaultSecretStore(HttpClient http, HashiCorpVaultOptions options, bool isDevelopment, TimeProvider time, TimeSpan timeout)
    {
        var address = SecretHttp.RequireSecureAddress(options.Address, "Secrets:HashiCorp:Address");
        http.BaseAddress = address;
        _http = http;
        _options = options;
        _time = time;
        _timeout = timeout;

        switch (options.AuthMethod)
        {
            case "Token":
                if (!isDevelopment)
                {
                    throw new SecretConfigurationException("Secrets:HashiCorp:AuthMethod=Token (a static token) is accepted only in Development; use Kubernetes or AppRole.");
                }

                if (string.IsNullOrWhiteSpace(options.Token))
                {
                    throw new SecretConfigurationException("Secrets:HashiCorp:Token is required for AuthMethod=Token.");
                }

                _staticToken = true;
                _token = options.Token;
                break;
            case "Kubernetes":
                if (string.IsNullOrWhiteSpace(options.Role))
                {
                    throw new SecretConfigurationException("Secrets:HashiCorp:Role is required for Kubernetes auth.");
                }

                break;
            case "AppRole":
                if (string.IsNullOrWhiteSpace(options.RoleId) || string.IsNullOrWhiteSpace(options.SecretIdPath))
                {
                    throw new SecretConfigurationException("Secrets:HashiCorp:RoleId and SecretIdPath (a mounted file) are required for AppRole auth.");
                }

                break;
            default:
                throw new SecretConfigurationException("Secrets:HashiCorp:AuthMethod must be Kubernetes, AppRole or Token (Development only).");
        }

        var mount = RequireSegments(options.Mount, "Mount");
        var prefix = RequireSegments(options.PathPrefix, "PathPrefix");
        _basePath = $"{mount}/data/{prefix}";
        _metadataPath = $"{mount}/metadata/{prefix}";
        _ = RequireSegments(options.KubernetesMount, "KubernetesMount");
        _ = RequireSegments(options.AppRoleMount, "AppRoleMount");
        _ = RequireSegments(options.LeaseMount, "LeaseMount");
    }

    /// <inheritdoc/>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct) => ReadAsync(name, null, ct);

    /// <inheritdoc/>
    /// <exception cref="SecretNotFoundException">The version label is not a positive integer or does not exist.</exception>
    public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct)
    {
        if (!int.TryParse(version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) || n < 1)
        {
            throw new SecretNotFoundException();
        }

        return ReadAsync(name, n, ct);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. GET the KV v2 metadata path of the secret.
    /// 2. Map every entry of data.versions to version metadata, newest first.
    /// </remarks>
    public async Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct)
    {
        var metaPath = _metadataPath + "/" + name.Value;
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, "v1/" + metaPath), ct).ConfigureAwait(false);
        SecretHttp.ThrowForStatus(response.StatusCode);
        using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("data", out var data) || !data.TryGetProperty("versions", out var versions) || versions.ValueKind != JsonValueKind.Object)
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
        }

        var list = new List<SecretVersionInfo>();
        foreach (var v in versions.EnumerateObject())
        {
            DateTimeOffset? created = v.Value.TryGetProperty("created_time", out var c) && c.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(c.GetString(), out var dt) ? dt : null;
            var destroyed = v.Value.TryGetProperty("destroyed", out var d) && d.ValueKind == JsonValueKind.True;
            var deleted = v.Value.TryGetProperty("deletion_time", out var del) && del.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(del.GetString());
            list.Add(new SecretVersionInfo(v.Name, created, destroyed || deleted));
        }

        return list.OrderByDescending(v => int.TryParse(v.Version, out var n) ? n : 0).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. POST v1/&lt;LeaseMount&gt;/creds/&lt;role&gt; (the role is URL-escaped).
    /// 2. Read lease_id and lease_duration, and the generated credential from the response's data object (string, number and boolean members become
    ///    string fields; a nested value, an empty object or a missing object leaves the fields null). The fields travel in a redacted SecretFields,
    ///    never in a log or exception.
    /// </remarks>
    public async Task<SecretLeaseGrant> IssueLeaseAsync(string target, string role, CancellationToken ct)
    {
        using var response = await SendAuthorizedAsync(
            () => new HttpRequestMessage(HttpMethod.Post, $"v1/{_options.LeaseMount}/creds/{Uri.EscapeDataString(role)}"), ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest && await IsUnknownRoleAsync(response, ct).ConfigureAwait(false))
        {
            // SE-R01: the database engine answers 400 "unknown role" (and a missing mount path 404) for a role nobody created: the same not-found result, so the Broker can say LoginNotInVault.
            throw new SecretNotFoundException();
        }

        SecretHttp.ThrowForStatus(response.StatusCode);
        using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (!root.TryGetProperty("lease_id", out var id) || id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString())
            || !root.TryGetProperty("lease_duration", out var dur) || !dur.TryGetInt32(out var seconds) || seconds < 0)
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
        }

        // The grant is returned even when the data object is missing or has a shape this platform cannot deliver (fields stay null): the lease already
        // exists in the vault, so the caller (the Broker backend) needs its id to revoke it instead of orphaning it.
        SecretFields? fields = null;
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var deliverable = true;
            foreach (var member in data.EnumerateObject())
            {
                switch (member.Value.ValueKind)
                {
                    case JsonValueKind.String:
                        map[member.Name] = member.Value.GetString() ?? string.Empty;
                        break;
                    case JsonValueKind.Number:
                    case JsonValueKind.True:
                    case JsonValueKind.False:
                        map[member.Name] = member.Value.GetRawText();
                        break;
                    default:
                        deliverable = false;
                        break;
                }
            }

            fields = deliverable && map.Count > 0 ? new SecretFields(map) : null;
        }

        return new SecretLeaseGrant(id.GetString()!, TimeSpan.FromSeconds(seconds), fields);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// build-project-connections R3-B4, SE-R01 (dynamic branch). Existence of a login's dynamic ROLE by status only.
    /// Steps:
    /// 1. GET v1/&lt;LeaseMount&gt;/roles/&lt;role&gt; (the role is URL-escaped); the response body is never read.
    /// 2. 200 is Present, 404 is Absent; every other status, a timeout, a refusal or a transport failure is Unknown (never Absent).
    /// </remarks>
    public async Task<SecretExistence> RoleExistsAsync(string role, CancellationToken ct)
    {
        try
        {
            using var response = await SendAuthorizedAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"v1/{_options.LeaseMount}/roles/{Uri.EscapeDataString(role)}"), ct).ConfigureAwait(false);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => SecretExistence.Present,
                HttpStatusCode.NotFound => SecretExistence.Absent,
                _ => SecretExistence.Unknown,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return SecretExistence.Unknown;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// build-project-connections R3-B4, SE-R04 (static KV v2 store). Existence by the METADATA endpoint only (GET v1/&lt;mount&gt;/metadata/&lt;prefix&gt;/&lt;name&gt;), never /data/.
    /// Steps:
    /// 1. GET the metadata path. 404 is Absent.
    /// 2. 200: the entry is Present only when its current version exists and is neither destroyed nor deleted (a deletion_time in the past); a deleted or destroyed current version is Absent;
    ///    a body that cannot be read is Unknown.
    /// 3. Every other status, a timeout, a refusal or a transport failure is Unknown (never Absent). Nothing from the response is returned or logged.
    /// </remarks>
    public async Task<SecretExistence> ExistsAsync(SecretName name, CancellationToken ct)
    {
        try
        {
            var metaPath = _metadataPath + "/" + name.Value;
            using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, "v1/" + metaPath), ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return SecretExistence.Absent;
            }

            if (!response.IsSuccessStatusCode)
            {
                return SecretExistence.Unknown;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("current_version", out var current) || !current.TryGetInt32(out var currentVersion)
                || !data.TryGetProperty("versions", out var versions) || versions.ValueKind != JsonValueKind.Object)
            {
                return SecretExistence.Unknown;
            }

            if (currentVersion < 1 || !versions.TryGetProperty(currentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), out var version) || version.ValueKind != JsonValueKind.Object)
            {
                return SecretExistence.Absent;
            }

            var destroyed = version.TryGetProperty("destroyed", out var d) && d.ValueKind == JsonValueKind.True;
            var deleted = version.TryGetProperty("deletion_time", out var del) && del.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(del.GetString())
                && DateTimeOffset.TryParse(del.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var deletedAt) && deletedAt <= _time.GetUtcNow();
            return destroyed || deleted ? SecretExistence.Absent : SecretExistence.Present;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return SecretExistence.Unknown;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Accept only a lease id equal to &lt;LeaseMount&gt;/creds/&lt;role&gt;/&lt;alphanumeric id&gt; for the given role; anything else is refused before any call.
    /// 2. PUT v1/sys/leases/revoke/&lt;lease id&gt; (the path form, so a Vault policy can be limited to sys/leases/revoke/&lt;LeaseMount&gt;/creds/*).
    /// </remarks>
    public async Task RevokeLeaseAsync(string role, string leaseId, CancellationToken ct)
    {
        var expected = $"{_options.LeaseMount.Trim('/')}/creds/{role}/";
        if (string.IsNullOrEmpty(role) || string.IsNullOrEmpty(leaseId) || !leaseId.StartsWith(expected, StringComparison.Ordinal)
            || leaseId.Length == expected.Length || !leaseId[expected.Length..].All(char.IsAsciiLetterOrDigit))
        {
            throw new SecretAccessDeniedException();
        }

        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Put, "v1/sys/leases/revoke/" + leaseId), ct).ConfigureAwait(false);
        SecretHttp.ThrowForStatus(response.StatusCode);
    }

    /// <summary>Reads a KV v2 secret (current or a given version).</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="version">A version number or null for the current one.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The value with metadata.</returns>
    /// <remarks>
    /// Steps:
    /// 1. GET v1/&lt;mount&gt;/data/&lt;prefix&gt;/&lt;name&gt;[?version=N].
    /// 2. Map the status (404 not found, 401/403 denied, other errors unavailable).
    /// 3. Read data.data.value, data.metadata.version and created_time.
    /// </remarks>
    private async Task<SecretValue> ReadAsync(SecretName name, int? version, CancellationToken ct)
    {
        var uri = $"v1/{_basePath}/{name.Value}" + (version is { } v ? $"?version={v}" : string.Empty);
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, uri), ct).ConfigureAwait(false);
        SecretHttp.ThrowForStatus(response.StatusCode);
        using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("data", out var outer)
            || !outer.TryGetProperty("data", out var inner) || inner.ValueKind != JsonValueKind.Object
            || !inner.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
        }

        var versionLabel = "0";
        DateTimeOffset? created = null;
        if (outer.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object)
        {
            if (meta.TryGetProperty("version", out var ver) && ver.TryGetInt32(out var vn))
            {
                versionLabel = vn.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (meta.TryGetProperty("created_time", out var ct2) && ct2.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(ct2.GetString(), out var parsed))
            {
                created = parsed;
            }
        }

        return new SecretValue(value.GetString()!, versionLabel, _time.GetUtcNow(), created);
    }

    /// <summary>Sends a request with the client token, logging in first and once more after a 403.</summary>
    /// <param name="build">Creates a fresh request each attempt.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The response.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ensure a valid client token (login when none or near expiry).
    /// 2. Send with X-Vault-Token (and the namespace header).
    /// 3. On 403 with a login-based method: drop the token, log in again, retry once.
    /// </remarks>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await EnsureTokenAsync(ct).ConfigureAwait(false);
            var request = build();
            request.Headers.Add("X-Vault-Token", token);
            if (!string.IsNullOrWhiteSpace(_options.Namespace))
            {
                request.Headers.Add("X-Vault-Namespace", _options.Namespace);
            }

            var response = await SecretHttp.SendAsync(_http, request, _timeout, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden && !_staticToken && attempt == 0)
            {
                response.Dispose();
                _token = null;
                continue;
            }

            return response;
        }
    }

    /// <summary>Returns a valid client token, logging in when needed.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The token (never logged).</returns>
    private async Task<string> EnsureTokenAsync(CancellationToken ct)
    {
        if (_staticToken)
        {
            return _token!;
        }

        if (_token is { } current && _time.GetUtcNow() < _tokenValidUntil)
        {
            return current;
        }

        await _loginGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } again && _time.GetUtcNow() < _tokenValidUntil)
            {
                return again;
            }

            return await LoginAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _loginGate.Release();
        }
    }

    /// <summary>Logs in with Kubernetes or AppRole credentials read from files.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The new client token.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the service account JWT, or the AppRole secret id, from the configured file.
    /// 2. POST to v1/auth/&lt;mount&gt;/login (unauthenticated).
    /// 3. Read auth.client_token and lease_duration; the token is valid for 80 percent of the lease.
    /// </remarks>
    private async Task<string> LoginAsync(CancellationToken ct)
    {
        string path;
        object body;
        try
        {
            if (_options.AuthMethod == "Kubernetes")
            {
                path = $"v1/auth/{_options.KubernetesMount}/login";
                body = new { role = _options.Role, jwt = (await File.ReadAllTextAsync(_options.JwtPath, ct).ConfigureAwait(false)).Trim() };
            }
            else
            {
                path = $"v1/auth/{_options.AppRoleMount}/login";
                body = new { role_id = _options.RoleId, secret_id = (await File.ReadAllTextAsync(_options.SecretIdPath!, ct).ConfigureAwait(false)).Trim() };
            }
        }
        catch (IOException ex)
        {
            throw new SecretProviderUnavailableException("The vault login credential file could not be read.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new SecretProviderUnavailableException("The vault login credential file could not be read.", ex);
        }

        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(_options.Namespace))
        {
            request.Headers.Add("X-Vault-Namespace", _options.Namespace);
        }

        using var response = await SecretHttp.SendAsync(_http, request, _timeout, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new SecretAccessDeniedException();
        }

        SecretHttp.ThrowForStatus(response.StatusCode);
        using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("auth", out var auth)
            || !auth.TryGetProperty("client_token", out var token) || token.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(token.GetString()))
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
        }

        var lease = auth.TryGetProperty("lease_duration", out var ld) && ld.TryGetInt32(out var s) && s > 0 ? s : 300;
        _token = token.GetString()!;
        _tokenValidUntil = _time.GetUtcNow() + TimeSpan.FromSeconds(lease * 0.8);
        return _token;
    }

    /// <summary>Tells whether a 400 answer says the dynamic role is unknown (the errors array holds "unknown role" or "role ... not found"). The text is only compared, never returned or logged.</summary>
    /// <param name="response">The 400 response (its body is already buffered).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True for an unknown-role answer; false for any other 400 or an unreadable body.</returns>
    private static async Task<bool> IsUnknownRoleAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var error in errors.EnumerateArray())
            {
                var text = error.ValueKind == JsonValueKind.String ? error.GetString() : null;
                if (text is not null && (text.Contains("unknown role", StringComparison.OrdinalIgnoreCase)
                    || (text.Contains("role", StringComparison.OrdinalIgnoreCase) && text.Contains("not found", StringComparison.OrdinalIgnoreCase))))
                {
                    return true;
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Parses a JSON response body, mapping malformed bodies to the typed failure.</summary>
    /// <param name="response">The response.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The document; the caller disposes it.</returns>
    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.", ex);
        }
    }

    /// <summary>Validates a slash-separated path made of safe segments.</summary>
    /// <param name="value">The configured mount or prefix.</param>
    /// <param name="setting">The setting name, for the error text.</param>
    /// <returns>The trimmed value.</returns>
    private static string RequireSegments(string value, string setting)
    {
        var trimmed = (value ?? string.Empty).Trim('/');
        if (trimmed.Length == 0 || trimmed.Split('/').Any(s => s.Length == 0 || s == "." || s == ".." || !s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
        {
            throw new SecretConfigurationException($"Secrets:HashiCorp:{setting} must be one or more '/'-separated segments of letters, digits, '-', '_' or '.'.");
        }

        return trimmed;
    }
}
