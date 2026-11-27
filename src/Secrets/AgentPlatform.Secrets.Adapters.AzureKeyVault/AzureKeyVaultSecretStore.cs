// File: AzureKeyVaultSecretStore.cs
// Azure Key Vault adapter over the data plane REST API (no SDK):
//   GET https://<vault>.vault.azure.net/secrets/<name>[/<version>]?api-version=7.4   and   .../secrets/<name>/versions?api-version=7.4
// A logical name maps to the Key Vault name "<PathPrefix>-<name with '/' replaced by '-'>" (Key Vault names have no hierarchy).
// Auth is workload identity only, no client secret ever:
//   * workload identity federation: AZURE_FEDERATED_TOKEN_FILE + AZURE_CLIENT_ID + AZURE_TENANT_ID -> client_assertion exchanged at the
//     Microsoft identity platform token endpoint;
//   * managed identity: IDENTITY_ENDPOINT / IDENTITY_HEADER (App Service, Container Apps), otherwise the IMDS endpoint.
// The access token is cached until shortly before it expires and re-acquired once on a 401. TLS validation is the platform default.
// Environment values are read through an injectable lookup so tests do not touch the process environment.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Adapters.AzureKeyVault;

/// <summary>Settings of the Azure Key Vault adapter, bound from "Secrets:AzureKeyVault".</summary>
public sealed class AzureKeyVaultOptions
{
    /// <summary>The configuration section path.</summary>
    public const string SectionPath = "Secrets:AzureKeyVault";

    /// <summary>Gets or sets the vault name (the host label of https://&lt;name&gt;.vault.azure.net). Ignored when VaultUri is set.</summary>
    public string? VaultName { get; set; }

    /// <summary>Gets or sets the full vault URI (sovereign clouds or private endpoints). https only.</summary>
    public string? VaultUri { get; set; }

    /// <summary>Gets or sets an optional prefix prepended to every Key Vault secret name (use a different one per purpose).</summary>
    public string PathPrefix { get; set; } = string.Empty;

    /// <summary>Gets or sets the token authority (default https://login.microsoftonline.com).</summary>
    public string Authority { get; set; } = "https://login.microsoftonline.com";

    /// <summary>Gets or sets the token audience (default https://vault.azure.net).</summary>
    public string Resource { get; set; } = "https://vault.azure.net";
}

/// <summary>Azure Key Vault secret store (workload identity or managed identity).</summary>
public sealed class AzureKeyVaultSecretStore : ISecretStore, ISecretExistenceStore
{
    private const string ApiVersion = "7.4";
    private const string ImdsTokenUrl = "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01";

    private readonly HttpClient _http;
    private readonly AzureKeyVaultOptions _options;
    private readonly Func<string, string?> _environment;
    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;
    private readonly Uri _vault;
    private readonly string _prefix;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenValidUntil = DateTimeOffset.MinValue;

    /// <summary>Creates the store.</summary>
    /// <param name="http">An HttpClient without credentials.</param>
    /// <param name="options">The settings.</param>
    /// <param name="environment">Looks up an environment variable (null when unset).</param>
    /// <param name="time">The clock.</param>
    /// <param name="timeout">The per-request timeout.</param>
    /// <param name="isDevelopment">Whether the host environment is Development (a non-https token Authority is accepted only then, VS-09).</param>
    /// <exception cref="SecretConfigurationException">No or insecure vault address, an insecure token authority outside Development, or an unsafe prefix.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the vault URI from VaultUri or https://&lt;VaultName&gt;.vault.azure.net/ and require https.
    /// 2. Validate the prefix (letters, digits, hyphens).
    /// 3. Require the token Authority to be an absolute https URL with no credentials outside Development (the client assertion goes there).
    /// </remarks>
    public AzureKeyVaultSecretStore(HttpClient http, AzureKeyVaultOptions options, Func<string, string?> environment, TimeProvider time, TimeSpan timeout, bool isDevelopment = false)
    {
        if (isDevelopment)
        {
            _ = SecretHttp.RequireSecureAddress(options.Authority, "Secrets:AzureKeyVault:Authority");
        }
        else if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority) || authority.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(authority.UserInfo))
        {
            throw new SecretConfigurationException("Secrets:AzureKeyVault:Authority must be an absolute https URL with no credentials in it outside Development.");
        }

        string? address = options.VaultUri;
        if (string.IsNullOrWhiteSpace(address) && !string.IsNullOrWhiteSpace(options.VaultName))
        {
            if (!options.VaultName.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                throw new SecretConfigurationException("Secrets:AzureKeyVault:VaultName must contain only letters, digits and hyphens.");
            }

            address = $"https://{options.VaultName}.vault.azure.net/";
        }

        var uri = SecretHttp.RequireSecureAddress(address, "Secrets:AzureKeyVault:VaultUri");
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new SecretConfigurationException("Secrets:AzureKeyVault:VaultUri must be https.");
        }

        var prefix = options.PathPrefix.Trim('-');
        if (!prefix.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            throw new SecretConfigurationException("Secrets:AzureKeyVault:PathPrefix must contain only letters, digits and hyphens.");
        }

        _vault = uri;
        _prefix = prefix.Length == 0 ? string.Empty : prefix + "-";
        _http = http;
        _options = options;
        _environment = environment;
        _time = time;
        _timeout = timeout;
    }

    /// <inheritdoc/>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct) => ReadAsync(name, null, ct);

    /// <inheritdoc/>
    /// <exception cref="SecretNotFoundException">The version label is not a Key Vault version id (hex).</exception>
    public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct)
    {
        if (version.Length is < 1 or > 64 || !version.All(char.IsAsciiHexDigit))
        {
            throw new SecretNotFoundException();
        }

        return ReadAsync(name, version, ct);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. GET .../secrets/&lt;name&gt;/versions, following nextLink only when it stays on the vault host.
    /// 2. Map each item id to its version (the last path segment) and created attribute; newest first.
    /// </remarks>
    public async Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct)
    {
        var list = new List<SecretVersionInfo>();
        Uri? next = new Uri(_vault, $"secrets/{_prefix}{name.Flattened}/versions?api-version={ApiVersion}");
        for (var page = 0; next is not null && page < 20; page++)
        {
            var url = next;
            using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
            SecretHttp.ThrowForStatus(response.StatusCode);
            using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("value", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                throw Unusable();
            }

            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) && id.GetString() is { } idText)
                {
                    var attrs = item.TryGetProperty("attributes", out var a) ? a : default;
                    var enabled = !(attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False);
                    list.Add(new SecretVersionInfo(idText[(idText.LastIndexOf('/') + 1)..], Epoch(attrs, "created"), !enabled));
                }
            }

            next = doc.RootElement.TryGetProperty("nextLink", out var nl) && nl.ValueKind == JsonValueKind.String
                   && Uri.TryCreate(nl.GetString(), UriKind.Absolute, out var nextUri) && nextUri.Host == _vault.Host
                ? nextUri
                : null;
        }

        return list.OrderByDescending(v => v.CreatedAt).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// build-project-connections R3-B4, SE-R04. Existence by the versions LISTING only (never GET secrets/&lt;name&gt;, which returns the value).
    /// Steps:
    /// 1. GET .../secrets/&lt;name&gt;/versions, following nextLink only on the vault's own origin (host, https, port; any other link is Unknown, SE-R3-06) (at most 20 pages); the items carry ids and attributes, never values.
    /// 2. 404, or a listing with no item, is Absent. The NEWEST version (by created) must be enabled and not past its exp attribute to be Present; a disabled or expired newest version is Absent.
    /// 3. Every other status, a timeout, a permission refusal or an unreadable body is Unknown (never Absent). No exception text is surfaced.
    /// </remarks>
    public async Task<SecretExistence> ExistsAsync(SecretName name, CancellationToken ct)
    {
        try
        {
            var newestCreated = long.MinValue;
            var newestUsable = false;
            var any = false;
            Uri? next = new Uri(_vault, $"secrets/{_prefix}{name.Flattened}/versions?api-version={ApiVersion}");
            for (var page = 0; next is not null && page < 20; page++)
            {
                var url = next;
                using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return SecretExistence.Absent;
                }

                if (!response.IsSuccessStatusCode)
                {
                    return SecretExistence.Unknown;
                }

                using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
                if (!doc.RootElement.TryGetProperty("value", out var items) || items.ValueKind != JsonValueKind.Array)
                {
                    return SecretExistence.Unknown;
                }

                foreach (var item in items.EnumerateArray())
                {
                    any = true;
                    var attrs = item.TryGetProperty("attributes", out var a) ? a : default;
                    var created = Epoch(attrs, "created")?.ToUnixTimeSeconds() ?? 0;
                    var enabled = !(attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False);
                    var expired = Epoch(attrs, "exp") is { } exp && exp <= _time.GetUtcNow();
                    if (created >= newestCreated)
                    {
                        newestCreated = created;
                        newestUsable = enabled && !expired;
                    }
                }

                if (doc.RootElement.TryGetProperty("nextLink", out var nl) && nl.ValueKind == JsonValueKind.String)
                {
                    // SE-R3-06: a next page is followed only on the vault's own origin (host, https and port); any other link is not followed and the answer is Unknown (the listing is incomplete).
                    if (!Uri.TryCreate(nl.GetString(), UriKind.Absolute, out var nextUri)
                        || nextUri.Host != _vault.Host || nextUri.Scheme != Uri.UriSchemeHttps || nextUri.Port != _vault.Port)
                    {
                        return SecretExistence.Unknown;
                    }

                    next = nextUri;
                }
                else
                {
                    next = null;
                }
            }

            return !any ? SecretExistence.Absent : newestUsable ? SecretExistence.Present : SecretExistence.Absent;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return SecretExistence.Unknown;
        }
    }

    /// <summary>Reads one secret version from the data plane.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="version">A Key Vault version id or null for the current one.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The value.</returns>
    private async Task<SecretValue> ReadAsync(SecretName name, string? version, CancellationToken ct)
    {
        var path = $"secrets/{_prefix}{name.Flattened}" + (version is null ? string.Empty : "/" + version) + $"?api-version={ApiVersion}";
        var url = new Uri(_vault, path);
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
        SecretHttp.ThrowForStatus(response.StatusCode);
        using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Unusable();
        }

        var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        var versionLabel = id is null ? "unknown" : id[(id.LastIndexOf('/') + 1)..];
        var attrs = root.TryGetProperty("attributes", out var a) ? a : default;
        return new SecretValue(value.GetString()!, versionLabel, _time.GetUtcNow(), Epoch(attrs, "updated") ?? Epoch(attrs, "created"), Epoch(attrs, "exp"));
    }

    /// <summary>Sends an authorised request, acquiring a token first and once more after a 401.</summary>
    /// <param name="build">Creates a fresh request each attempt.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The response.</returns>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await EnsureTokenAsync(ct).ConfigureAwait(false);
            var request = build();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var response = await SecretHttp.SendAsync(_http, request, _timeout, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                response.Dispose();
                _token = null;
                continue;
            }

            return response;
        }
    }

    /// <summary>Returns a valid access token, acquiring one when needed.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The token (never logged).</returns>
    private async Task<string> EnsureTokenAsync(CancellationToken ct)
    {
        if (_token is { } current && _time.GetUtcNow() < _tokenValidUntil)
        {
            return current;
        }

        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } again && _time.GetUtcNow() < _tokenValidUntil)
            {
                return again;
            }

            return await AcquireTokenAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    /// <summary>Acquires an access token by workload identity federation or managed identity.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The access token.</returns>
    /// <remarks>
    /// Steps:
    /// 1. When AZURE_FEDERATED_TOKEN_FILE is set: read the assertion file and POST a client_credentials request with client_assertion
    ///    to {Authority}/{AZURE_TENANT_ID}/oauth2/v2.0/token (no client secret exists in this flow).
    /// 2. Else when IDENTITY_ENDPOINT is set: GET it with X-IDENTITY-HEADER (App Service style managed identity).
    /// 3. Else GET the IMDS endpoint with "Metadata: true".
    /// 4. Read access_token and expires_in (or expires_on); valid for 90 percent of the lifetime.
    /// </remarks>
    private async Task<string> AcquireTokenAsync(CancellationToken ct)
    {
        HttpRequestMessage request;
        var federated = _environment("AZURE_FEDERATED_TOKEN_FILE");
        if (!string.IsNullOrWhiteSpace(federated))
        {
            var tenant = _environment("AZURE_TENANT_ID");
            var client = _environment("AZURE_CLIENT_ID");
            if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(client)
                || !tenant.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))
            {
                throw new SecretConfigurationException("Workload identity needs AZURE_TENANT_ID and AZURE_CLIENT_ID alongside AZURE_FEDERATED_TOKEN_FILE.");
            }

            string assertion;
            try
            {
                assertion = (await File.ReadAllTextAsync(federated, ct).ConfigureAwait(false)).Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SecretProviderUnavailableException("The workload identity token file could not be read.", ex);
            }

            request = new HttpRequestMessage(HttpMethod.Post, $"{_options.Authority.TrimEnd('/')}/{tenant}/oauth2/v2.0/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = client,
                    ["scope"] = _options.Resource.TrimEnd('/') + "/.default",
                    ["grant_type"] = "client_credentials",
                    ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
                    ["client_assertion"] = assertion,
                }),
            };
        }
        else if (_environment("IDENTITY_ENDPOINT") is { Length: > 0 } endpoint)
        {
            request = new HttpRequestMessage(HttpMethod.Get, $"{endpoint}?resource={Uri.EscapeDataString(_options.Resource)}&api-version=2019-08-01");
            request.Headers.Add("X-IDENTITY-HEADER", _environment("IDENTITY_HEADER") ?? string.Empty);
        }
        else
        {
            request = new HttpRequestMessage(HttpMethod.Get, $"{ImdsTokenUrl}&resource={Uri.EscapeDataString(_options.Resource)}");
            request.Headers.Add("Metadata", "true");
        }

        using var response = await SecretHttp.SendAsync(_http, request, _timeout, ct).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 400 and < 500)
        {
            throw new SecretAccessDeniedException();
        }

        SecretHttp.ThrowForStatus(response.StatusCode);
        using var doc = await ParseAsync(response, ct).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("access_token", out var token) || token.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(token.GetString()))
        {
            throw Unusable();
        }

        var seconds = 3600d;
        if (doc.RootElement.TryGetProperty("expires_in", out var ei))
        {
            seconds = ei.ValueKind == JsonValueKind.Number && ei.TryGetDouble(out var n) ? n : double.TryParse(ei.GetString(), out var p) ? p : seconds;
        }

        _token = token.GetString()!;
        _tokenValidUntil = _time.GetUtcNow() + TimeSpan.FromSeconds(Math.Max(30, seconds * 0.9));
        return _token;
    }

    /// <summary>Reads a Unix-seconds attribute as a timestamp.</summary>
    /// <param name="attributes">The attributes object (or default).</param>
    /// <param name="name">The attribute name.</param>
    /// <returns>The time, or null when absent.</returns>
    private static DateTimeOffset? Epoch(JsonElement attributes, string name) =>
        attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty(name, out var v) && v.TryGetInt64(out var s)
            ? DateTimeOffset.FromUnixTimeSeconds(s)
            : null;

    /// <summary>Parses a JSON body.</summary>
    /// <param name="response">The response.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The document.</returns>
    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (JsonException ex)
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.", ex);
        }
    }

    private static SecretProviderUnavailableException Unusable() => new("The secret vault returned an unusable response.");
}
