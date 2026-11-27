// File: FakeVaults.cs
// In-memory HTTP fakes that speak the REST shape of each vault, so the REAL adapters run unchanged against them (recorded-style HTTP, no network):
//   FakeHashiCorp  KV v2 (data, metadata), dynamic leases, Kubernetes login with token expiry.
//   FakeAzure      Key Vault data plane plus the managed identity / workload identity token endpoints.
//   FakeConjur     authn-jwt authenticate, variable read with version, variable resource (version list).
// Each records the request lines it saw (so tests can assert what was and was not sent) and can be switched to deny, hang or fail.

using System.Net;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.Secrets.Tests;

/// <summary>How a fake vault answers.</summary>
public enum VaultMode
{
    /// <summary>Normal service.</summary>
    Normal,

    /// <summary>Every data request is refused with 403.</summary>
    Deny,

    /// <summary>Requests never complete (until cancelled).</summary>
    Hang,

    /// <summary>Every data request fails with 500.</summary>
    ServerError,
}

/// <summary>Base of the fakes: versioned values by physical key, mode, request log.</summary>
public abstract class FakeVault : HttpMessageHandler
{
    private readonly object _gate = new();

    /// <summary>Gets the versions of each secret, by the vault's own physical key.</summary>
    protected Dictionary<string, List<string>> Store { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets how the vault answers.</summary>
    public VaultMode Mode { get; set; }

    /// <summary>Gets the "METHOD path-and-query" of every request seen.</summary>
    public List<string> Requests { get; } = new();

    /// <summary>Gets the physical key a logical name is stored under (what an exception message must never contain).</summary>
    /// <param name="logicalName">The logical name.</param>
    /// <returns>The physical key.</returns>
    public abstract string PhysicalKey(string logicalName);

    /// <summary>Appends a version of a secret.</summary>
    /// <param name="logicalName">The logical name.</param>
    /// <param name="value">The value.</param>
    public void Put(string logicalName, string value)
    {
        lock (_gate)
        {
            var key = PhysicalKey(logicalName);
            if (!Store.TryGetValue(key, out var list))
            {
                Store[key] = list = new List<string>();
            }

            list.Add(value);
        }
    }

    /// <summary>Handles one request after the mode checks.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The response.</returns>
    protected abstract HttpResponseMessage Handle(HttpRequestMessage request);

    /// <summary>Tells whether a request is part of authentication (never denied by the data-plane modes).</summary>
    /// <param name="request">The request.</param>
    /// <returns>True for token and login endpoints.</returns>
    protected abstract bool IsAuthRequest(HttpRequestMessage request);

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
        }

        if (!IsAuthRequest(request))
        {
            switch (Mode)
            {
                case VaultMode.Hang:
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                    break;
                case VaultMode.Deny:
                    return new HttpResponseMessage(HttpStatusCode.Forbidden);
                case VaultMode.ServerError:
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }
        }

        lock (_gate)
        {
            return Handle(request);
        }
    }

    /// <summary>Builds a JSON response.</summary>
    /// <param name="json">The body.</param>
    /// <param name="status">The status.</param>
    /// <returns>The response.</returns>
    protected static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>Reads a query parameter.</summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The parameter name.</param>
    /// <returns>The value or null.</returns>
    protected static string? Query(HttpRequestMessage request, string name) =>
        request.RequestUri!.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0] == name)?[1];
}

/// <summary>A HashiCorp Vault KV v2 plus lease fake.</summary>
public sealed class FakeHashiCorp : FakeVault
{
    private string _validToken = "static-token";

    /// <summary>Gets the number of logins served.</summary>
    public int Logins { get; private set; }

    /// <summary>Gets the lease ids revoked.</summary>
    public List<string> RevokedLeases { get; } = new();

    /// <summary>Gets or sets the lease duration the fake grants, in seconds.</summary>
    public int GrantedLeaseSeconds { get; set; } = 3600;

    /// <summary>Gets or sets the raw JSON of the lease response's "data" member (null keeps the default username and password; "" leaves the member out).</summary>
    public string? LeaseDataJson { get; set; }

    /// <summary>Gets or sets the dynamic roles that exist (null: every role exists). A role not in the set answers creds with <see cref="UnknownRoleStatus"/> and roles with 404 (build-project-connections R3-B4).</summary>
    public HashSet<string>? KnownRoles { get; set; }

    /// <summary>Gets or sets the status a creds request for an unknown role gets: 400 with the errors array "unknown role" (what Vault's database engine answers) or 404.</summary>
    public HttpStatusCode UnknownRoleStatus { get; set; } = HttpStatusCode.BadRequest;

    /// <summary>Gets or sets a value indicating whether the metadata reports the current version destroyed.</summary>
    public bool CurrentVersionDestroyed { get; set; }

    /// <summary>Gets or sets a value indicating whether the metadata reports the current version deleted (a deletion_time in the past).</summary>
    public bool CurrentVersionDeleted { get; set; }

    /// <summary>Gets the token the fake accepts right now.</summary>
    public string ValidToken => _validToken;

    /// <summary>Makes the currently issued client token invalid (a new login yields a new one).</summary>
    public void ExpireToken() => _validToken = "expired-" + Guid.NewGuid().ToString("N");

    /// <summary>Starts accepting the static dev token.</summary>
    public void AcceptStaticToken() => _validToken = "static-token";

    /// <inheritdoc/>
    public override string PhysicalKey(string logicalName) => $"secret/data/agentplatform/{logicalName}";

    /// <inheritdoc/>
    protected override bool IsAuthRequest(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.StartsWith("/v1/auth/", StringComparison.Ordinal);

    /// <inheritdoc/>
    protected override HttpResponseMessage Handle(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/v1/auth/", StringComparison.Ordinal))
        {
            Logins++;
            _validToken = $"client-token-{Logins}";
            return Json($"{{\"auth\":{{\"client_token\":\"{_validToken}\",\"lease_duration\":100}}}}");
        }

        if (!request.Headers.TryGetValues("X-Vault-Token", out var tokens) || tokens.Single() != _validToken)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }

        if (path.StartsWith("/v1/secret/metadata/agentplatform/", StringComparison.Ordinal))
        {
            var key = "secret/data/agentplatform/" + path["/v1/secret/metadata/agentplatform/".Length..];
            if (!Store.TryGetValue(key, out var versions))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var items = string.Join(",", versions.Select((_, i) =>
            {
                var current = i + 1 == versions.Count;
                var deletion = current && CurrentVersionDeleted ? "2026-11-18T11:00:00Z" : string.Empty;
                var destroyed = current && CurrentVersionDestroyed ? "true" : "false";
                return $"\"{i + 1}\":{{\"created_time\":\"2026-11-18T10:00:00Z\",\"deletion_time\":\"{deletion}\",\"destroyed\":{destroyed}}}";
            }));
            return Json($"{{\"data\":{{\"current_version\":{versions.Count},\"versions\":{{{items}}}}}}}");
        }

        if (path.StartsWith("/v1/secret/data/agentplatform/", StringComparison.Ordinal))
        {
            var key = "secret/data/agentplatform/" + path["/v1/secret/data/agentplatform/".Length..];
            if (!Store.TryGetValue(key, out var versions))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var wanted = Query(request, "version") is { } v ? int.Parse(v) : versions.Count;
            if (wanted < 1 || wanted > versions.Count)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var body = JsonSerializer.Serialize(new { data = new { data = new { value = versions[wanted - 1] }, metadata = new { version = wanted, created_time = "2026-11-18T10:00:00Z" } } });
            return Json(body);
        }

        if (path.StartsWith("/v1/database/roles/", StringComparison.Ordinal))
        {
            var role = path["/v1/database/roles/".Length..];
            return KnownRoles is not null && !KnownRoles.Contains(role)
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : Json("{\"data\":{\"db_name\":\"erp\",\"creation_statements\":[\"CREATE LOGIN role-statement-never-read\"]}}");
        }

        if (path.StartsWith("/v1/database/creds/", StringComparison.Ordinal))
        {
            var requestedRole = path["/v1/database/creds/".Length..];
            if (KnownRoles is not null && !KnownRoles.Contains(requestedRole))
            {
                return UnknownRoleStatus == HttpStatusCode.NotFound
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Json("{\"errors\":[\"unknown role: " + requestedRole + "\"]}", UnknownRoleStatus);
            }

            var data = LeaseDataJson switch
            {
                null => ",\"data\":{\"username\":\"u\",\"password\":\"pw-never-read\"}",
                "" => string.Empty,
                var raw => ",\"data\":" + raw,
            };
            return Json($"{{\"lease_id\":\"database/creds/{path["/v1/database/creds/".Length..]}/lease{Requests.Count}\",\"lease_duration\":{GrantedLeaseSeconds}{data}}}");
        }

        if (path.StartsWith("/v1/sys/leases/revoke/", StringComparison.Ordinal) && request.Method == HttpMethod.Put)
        {
            RevokedLeases.Add(path["/v1/sys/leases/revoke/".Length..]);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}

/// <summary>An Azure Key Vault data plane plus token endpoint fake.</summary>
public sealed class FakeAzure : FakeVault
{
    /// <summary>Gets the token request URLs (and form bodies) the fake saw.</summary>
    public List<string> TokenRequests { get; } = new();

    /// <summary>Gets the form body of the last workload identity token request.</summary>
    public string? LastTokenForm { get; private set; }

    /// <summary>Gets or sets a value indicating whether the newest version is disabled.</summary>
    public bool NewestDisabled { get; set; }

    /// <summary>Gets or sets a value indicating whether the newest version is past its exp attribute.</summary>
    public bool NewestExpired { get; set; }

    /// <summary>Gets or sets the nextLink the first versions page carries (the page that is asked for with a page query parameter has none).</summary>
    public string? NextLink { get; set; }

    /// <inheritdoc/>
    public override string PhysicalKey(string logicalName) => logicalName.Replace('/', '-');

    /// <inheritdoc/>
    protected override bool IsAuthRequest(HttpRequestMessage request) => IsTokenRequest(request);

    private static bool IsTokenRequest(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.Contains("oauth2", StringComparison.Ordinal) || request.RequestUri.Host == "169.254.169.254" || request.RequestUri.AbsolutePath.Contains("/msi/token", StringComparison.Ordinal);

    /// <summary>Builds the 32 hex character version id of the n-th version.</summary>
    /// <param name="n">One based version number.</param>
    /// <returns>The id.</returns>
    public static string VersionId(int n) => n.ToString("x32");

    /// <inheritdoc/>
    protected override HttpResponseMessage Handle(HttpRequestMessage request)
    {
        if (IsTokenRequest(request))
        {
            TokenRequests.Add($"{request.Method} {request.RequestUri}");
            if (request.Content is not null)
            {
                LastTokenForm = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }

            return Json("{\"access_token\":\"azure-access-token\",\"expires_in\":3600}");
        }

        if (request.Headers.Authorization?.Parameter != "azure-access-token")
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        var parts = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        if (parts[0] != "secrets" || parts.Length < 2 || !Store.TryGetValue(parts[1], out var versions))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (parts.Length == 3 && parts[2] == "versions")
        {
            var items = string.Join(",", versions.Select((_, i) =>
            {
                var newest = i + 1 == versions.Count;
                var enabled = !(newest && NewestDisabled) ? "true" : "false";
                var exp = newest && NewestExpired ? ",\"exp\":1600000000" : string.Empty;
                return $"{{\"id\":\"https://v.vault.azure.net/secrets/{parts[1]}/{VersionId(i + 1)}\",\"attributes\":{{\"enabled\":{enabled},\"created\":{1700000000 + i}{exp}}}}}";
            }));
            var link = NextLink is not null && Query(request, "page") is null ? $",\"nextLink\":\"{NextLink}\"" : string.Empty;
            return Json($"{{\"value\":[{items}]{link}}}");
        }

        var wanted = versions.Count;
        if (parts.Length == 3)
        {
            wanted = Enumerable.Range(1, versions.Count).FirstOrDefault(n => VersionId(n) == parts[2]);
            if (wanted == 0)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        return Json(JsonSerializer.Serialize(new
        {
            value = versions[wanted - 1],
            id = $"https://v.vault.azure.net/secrets/{parts[1]}/{VersionId(wanted)}",
            attributes = new { enabled = true, created = 1700000000 + wanted, updated = 1700000000 + wanted },
        }));
    }
}

/// <summary>A CyberArk Conjur fake (JWT authenticator, variables, resource metadata).</summary>
public sealed class FakeConjur : FakeVault
{
    /// <summary>Gets the number of authentications served.</summary>
    public int Authentications { get; private set; }

    /// <summary>Gets the form body of the last authentication request.</summary>
    public string? LastAuthBody { get; private set; }

    /// <summary>Creates a variable that exists but holds no version yet.</summary>
    /// <param name="logicalName">The logical name.</param>
    public void CreateEmpty(string logicalName)
    {
        lock (this)
        {
            Store[PhysicalKey(logicalName)] = new List<string>();
        }
    }

    /// <inheritdoc/>
    public override string PhysicalKey(string logicalName) => "agentplatform/" + logicalName;

    /// <inheritdoc/>
    protected override bool IsAuthRequest(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.Contains("/authenticate", StringComparison.Ordinal);

    /// <inheritdoc/>
    protected override HttpResponseMessage Handle(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.Contains("/authenticate", StringComparison.Ordinal))
        {
            Authentications++;
            LastAuthBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"conjur-token-{Authentications}") };
        }

        if (request.Headers.Authorization?.Parameter != $"token=\"conjur-token-{Authentications}\"")
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        const string variable = "/variable/";
        var at = request.RequestUri.AbsolutePath.IndexOf(variable, StringComparison.Ordinal);
        var id = Uri.UnescapeDataString(request.RequestUri.AbsoluteUri.Split(variable, 2)[1].Split('?')[0]);
        if (at < 0 || !Store.TryGetValue(id, out var versions))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (path.StartsWith("/resources/", StringComparison.Ordinal))
        {
            return Json($"{{\"secrets\":[{string.Join(",", versions.Select((_, i) => $"{{\"version\":{i + 1}}}"))}]}}");
        }

        var wanted = Query(request, "version") is { } v ? int.Parse(v) : versions.Count;
        return wanted >= 1 && wanted <= versions.Count
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(versions[wanted - 1]) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}
