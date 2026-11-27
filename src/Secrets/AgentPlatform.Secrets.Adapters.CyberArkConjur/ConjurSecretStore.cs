// File: ConjurSecretStore.cs
// CyberArk adapter, decided at pre-start: Conjur REST, not CCP. Conjur has a documented REST API, versioned variables and workload
// identity authenticators (JWT / Kubernetes); the Central Credential Provider only returns the current value and needs client certificates,
// so CCP is explicitly deferred (see docs/architecture/adr-vault-secrets.md). Plain HttpClient, no SDK.
//   Read     GET {url}/secrets/{account}/variable/{id}[?version=N]   (id = "<PathPrefix>/<logical name>", URL-encoded)
//   Versions GET {url}/resources/{account}/variable/{id}              (the "secrets" array carries each version number and expiry)
//   Auth     JWT authenticator: POST {url}/authn-jwt/{serviceId}/{account}/{login}/authenticate (the workload JWT read from a file) - the
//            workload identity path. API key authentication (POST {url}/authn/{account}/{login}/authenticate) is accepted ONLY in Development.
// The access token (about 8 minutes) is cached and re-acquired once on a 401. TLS validation is the platform default.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Adapters.CyberArkConjur;

/// <summary>Settings of the Conjur adapter, bound from "Secrets:CyberArkConjur".</summary>
public sealed class ConjurOptions
{
    /// <summary>The configuration section path.</summary>
    public const string SectionPath = "Secrets:CyberArkConjur";

    /// <summary>Gets or sets the Conjur appliance URL.</summary>
    public string? ApplianceUrl { get; set; }

    /// <summary>Gets or sets the Conjur account.</summary>
    public string Account { get; set; } = "default";

    /// <summary>Gets or sets the authenticator: Jwt, or ApiKey (Development only).</summary>
    public string Authenticator { get; set; } = "Jwt";

    /// <summary>Gets or sets the authn-jwt service id.</summary>
    public string? ServiceId { get; set; }

    /// <summary>Gets or sets the host identity (login), for example host/agentplatform/runner.</summary>
    public string? HostId { get; set; }

    /// <summary>Gets or sets the path of the workload identity JWT file.</summary>
    public string JwtPath { get; set; } = "/var/run/secrets/kubernetes.io/serviceaccount/token";

    /// <summary>Gets or sets the host API key (Development only).</summary>
    public string? ApiKey { get; set; }

    /// <summary>Gets or sets the variable id prefix.</summary>
    public string PathPrefix { get; set; } = "agentplatform";
}

/// <summary>Conjur secret store.</summary>
public sealed class ConjurSecretStore : ISecretStore, ISecretExistenceStore
{
    private readonly HttpClient _http;
    private readonly ConjurOptions _options;
    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;
    private readonly bool _apiKey;
    private readonly string _prefix;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _tokenValidUntil = DateTimeOffset.MinValue;

    /// <summary>Creates the store.</summary>
    /// <param name="http">An HttpClient without credentials.</param>
    /// <param name="options">The settings.</param>
    /// <param name="isDevelopment">Whether the host environment is Development (API key auth is accepted only then).</param>
    /// <param name="time">The clock.</param>
    /// <param name="timeout">The per-request timeout.</param>
    /// <exception cref="SecretConfigurationException">Insecure address, API key outside Development, or missing settings.</exception>
    public ConjurSecretStore(HttpClient http, ConjurOptions options, bool isDevelopment, TimeProvider time, TimeSpan timeout)
    {
        http.BaseAddress = SecretHttp.RequireSecureAddress(options.ApplianceUrl?.TrimEnd('/') + "/", "Secrets:CyberArkConjur:ApplianceUrl");
        if (!IsSafeToken(options.Account) || string.IsNullOrWhiteSpace(options.HostId))
        {
            throw new SecretConfigurationException("Secrets:CyberArkConjur:Account and HostId are required (letters, digits, '-', '_' and '.' in the account).");
        }

        switch (options.Authenticator)
        {
            case "Jwt":
                if (string.IsNullOrWhiteSpace(options.ServiceId) || !IsSafeToken(options.ServiceId))
                {
                    throw new SecretConfigurationException("Secrets:CyberArkConjur:ServiceId is required for the Jwt authenticator.");
                }

                break;
            case "ApiKey":
                if (!isDevelopment)
                {
                    throw new SecretConfigurationException("Secrets:CyberArkConjur:Authenticator=ApiKey is accepted only in Development; use Jwt.");
                }

                if (string.IsNullOrWhiteSpace(options.ApiKey))
                {
                    throw new SecretConfigurationException("Secrets:CyberArkConjur:ApiKey is required for the ApiKey authenticator.");
                }

                _apiKey = true;
                break;
            default:
                throw new SecretConfigurationException("Secrets:CyberArkConjur:Authenticator must be Jwt (or ApiKey in Development).");
        }

        var prefix = options.PathPrefix.Trim('/');
        if (prefix.Length > 0 && prefix.Split('/').Any(s => s.Length == 0 || s is "." or ".." || !s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
        {
            throw new SecretConfigurationException("Secrets:CyberArkConjur:PathPrefix must be '/'-separated segments of letters, digits, '-', '_' or '.'.");
        }

        _prefix = prefix.Length == 0 ? string.Empty : prefix + "/";
        _http = http;
        _options = options;
        _time = time;
        _timeout = timeout;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the variable's version metadata, then the value, then the metadata again (up to 3 rounds); the version label is used only when
    ///    both metadata reads agree, so the label always belongs to the value returned (a rotation between the calls forces another round).
    /// 2. When metadata is unavailable (a refused or failed read) or never settles, the label is a truncated SHA-256 of the value
    ///    ("sha256-" and 16 hex characters). A version is NEVER labelled "latest", so a rotation always changes the label.
    /// </remarks>
    public async Task<SecretValue> GetAsync(SecretName name, CancellationToken ct)
    {
        string text = string.Empty;
        string? version = null;
        DateTimeOffset? expires = null;
        for (var round = 0; round < 3 && version is null; round++)
        {
            var before = await TryCurrentVersionAsync(name, ct).ConfigureAwait(false);
            text = await ReadValueAsync(name, null, ct).ConfigureAwait(false);
            if (before is null)
            {
                break;
            }

            var after = await TryCurrentVersionAsync(name, ct).ConfigureAwait(false);
            if (after is not null && after.Value.Version == before.Value.Version)
            {
                version = after.Value.Version;
                expires = after.Value.ExpiresAt;
            }
            else if (after is null)
            {
                break;
            }
        }

        return new SecretValue(text, version ?? ValueDigestLabel(text), _time.GetUtcNow(), null, expires);
    }

    /// <summary>Reads the current version number and expiry of a variable, or null when the metadata cannot be read.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The newest version, or null when metadata is unavailable or empty.</returns>
    private async Task<(string Version, DateTimeOffset? ExpiresAt)?> TryCurrentVersionAsync(SecretName name, CancellationToken ct)
    {
        try
        {
            var versions = await FetchVersionsAsync(name, ct).ConfigureAwait(false);
            return versions.Count > 0 ? versions[0] : null;
        }
        catch (SecretException)
        {
            return null;
        }
    }

    /// <summary>Builds the fallback version label from the value itself.</summary>
    /// <param name="value">The secret value.</param>
    /// <returns>"sha256-" plus the first 16 hex characters of the SHA-256 of the value.</returns>
    private static string ValueDigestLabel(string value) =>
        "sha256-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)))[..16].ToLowerInvariant();

    /// <inheritdoc/>
    /// <exception cref="SecretNotFoundException">The version label is not a positive integer or does not exist.</exception>
    public async Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct)
    {
        if (!int.TryParse(version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) || n < 1)
        {
            throw new SecretNotFoundException();
        }

        var text = await ReadValueAsync(name, n, ct).ConfigureAwait(false);
        return new SecretValue(text, version, _time.GetUtcNow());
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct) =>
        (await FetchVersionsAsync(name, ct).ConfigureAwait(false)).Select(v => new SecretVersionInfo(v.Version, null, false)).ToList();

    /// <inheritdoc/>
    /// <remarks>
    /// build-project-connections R3-B4, SE-R04. Existence by the RESOURCE endpoint only (GET resources/&lt;account&gt;/variable/&lt;id&gt;), never /secrets/.
    /// Steps:
    /// 1. GET the resource. 404 is Absent (residual risk, documented: Conjur also answers 404 for a variable the identity may not see).
    /// 2. 200 is Present only when the JSON has a non-empty "secrets" array (a variable that exists but holds no version is Absent); an unreadable body is Unknown.
    /// 3. Every other status, a timeout, a refusal or a transport failure is Unknown (never Absent). Nothing from the response is returned or logged.
    /// </remarks>
    public async Task<SecretExistence> ExistsAsync(SecretName name, CancellationToken ct)
    {
        try
        {
            using var response = await SendAuthorizedAsync(
                () => new HttpRequestMessage(HttpMethod.Get, $"resources/{_options.Account}/variable/{VariableId(name)}"), ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return SecretExistence.Absent;
            }

            if (!response.IsSuccessStatusCode)
            {
                return SecretExistence.Unknown;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("secrets", out var secrets) && secrets.ValueKind == JsonValueKind.Array
                ? (secrets.GetArrayLength() > 0 ? SecretExistence.Present : SecretExistence.Absent)
                : SecretExistence.Unknown;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return SecretExistence.Unknown;
        }
    }

    private async Task<string> ReadValueAsync(SecretName name, int? version, CancellationToken ct)
    {
        var uri = $"secrets/{_options.Account}/variable/{VariableId(name)}" + (version is { } v ? $"?version={v}" : string.Empty);
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, uri), ct).ConfigureAwait(false);
        SecretHttp.ThrowForStatus(response.StatusCode);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task<List<(string Version, DateTimeOffset? ExpiresAt)>> FetchVersionsAsync(SecretName name, CancellationToken ct)
    {
        using var response = await SendAuthorizedAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"resources/{_options.Account}/variable/{VariableId(name)}"), ct).ConfigureAwait(false);
        SecretHttp.ThrowForStatus(response.StatusCode);
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var list = new List<(string, DateTimeOffset?)>();
            if (doc.RootElement.TryGetProperty("secrets", out var secrets) && secrets.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in secrets.EnumerateArray())
                {
                    if (s.TryGetProperty("version", out var v) && v.TryGetInt32(out var n))
                    {
                        DateTimeOffset? exp = s.TryGetProperty("expires_at", out var e) && e.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(e.GetString(), out var dt) ? dt : null;
                        list.Add((n.ToString(System.Globalization.CultureInfo.InvariantCulture), exp));
                    }
                }
            }

            return list.OrderByDescending(x => int.Parse(x.Item1, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        }
        catch (JsonException ex)
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.", ex);
        }
    }

    private string VariableId(SecretName name) => Uri.EscapeDataString(_prefix + name.Value);

    /// <summary>Sends a request with the Conjur access token, authenticating first and once more after a 401.</summary>
    /// <param name="build">Creates a fresh request each attempt.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The response.</returns>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var token = await EnsureTokenAsync(ct).ConfigureAwait(false);
            var request = build();
            request.Headers.Authorization = new AuthenticationHeaderValue("Token", $"token=\"{token}\"");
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

    private async Task<string> EnsureTokenAsync(CancellationToken ct)
    {
        if (_token is { } current && _time.GetUtcNow() < _tokenValidUntil)
        {
            return current;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } again && _time.GetUtcNow() < _tokenValidUntil)
            {
                return again;
            }

            return await AuthenticateAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Authenticates with the JWT authenticator (workload identity) or, in Development, the API key.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The base64 access token to put in the Authorization header.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Jwt: read the workload JWT file and POST it as the "jwt" form field to the authn-jwt authenticate URL.
    ///    ApiKey: POST the key as the body to the authn authenticate URL.
    /// 2. Ask for a base64 encoded token (Accept-Encoding: base64), which is exactly what the Authorization header carries.
    /// 3. Cache it for 5 of its 8 minutes.
    /// </remarks>
    private async Task<string> AuthenticateAsync(CancellationToken ct)
    {
        var login = Uri.EscapeDataString(_options.HostId!);
        HttpRequestMessage request;
        if (_apiKey)
        {
            request = new HttpRequestMessage(HttpMethod.Post, $"authn/{_options.Account}/{login}/authenticate")
            {
                Content = new StringContent(_options.ApiKey!, System.Text.Encoding.UTF8, "text/plain"),
            };
        }
        else
        {
            string jwt;
            try
            {
                jwt = (await File.ReadAllTextAsync(_options.JwtPath, ct).ConfigureAwait(false)).Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SecretProviderUnavailableException("The workload identity token file could not be read.", ex);
            }

            request = new HttpRequestMessage(HttpMethod.Post, $"authn-jwt/{_options.ServiceId}/{_options.Account}/{login}/authenticate")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["jwt"] = jwt }),
            };
        }

        request.Headers.TryAddWithoutValidation("Accept-Encoding", "base64");
        using var response = await SecretHttp.SendAsync(_http, request, _timeout, ct).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 400 and < 500)
        {
            throw new SecretAccessDeniedException();
        }

        SecretHttp.ThrowForStatus(response.StatusCode);
        var token = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
        if (token.Length == 0)
        {
            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
        }

        _token = token;
        _tokenValidUntil = _time.GetUtcNow() + TimeSpan.FromMinutes(5);
        return token;
    }

    private static bool IsSafeToken(string? s) =>
        !string.IsNullOrEmpty(s) && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
}
