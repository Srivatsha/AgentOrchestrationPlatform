// File: GraphMailboxClient.cs (lives in the Runner: mail egress exists only in the execution zone; the Platform API never loads it, EI-C03)
// The Microsoft Graph side of the IMailboxClient seam (threat model 5.7; controls EI-C45, Q7 architect decision). OFF BY DEFAULT: the factory serves the graph
// protocol only when EmailIntake:Graph:Enabled is true. NEVER TESTED AGAINST A REAL MICROSOFT 365 TENANT: only against a loopback stub (residual risk R-E9).
// Hand-built on the BCL HttpClient (no Graph SDK, owner rule): SocketsHttpHandler with redirects OFF, decompression OFF, a ConnectCallback that resolves once and
// connects only to an address the policy allows, 30 s per request, Retry-After honoured up to 120 s (once; beyond that THROTTLED).
//   * token: client credentials at {Authority}/{tenantId}/oauth2/v2.0/token, scope https://graph.microsoft.com/.default. The client secret is delivered to the
//     Runner by the Broker lease (Q7 residual risk: until a Broker token exchange exists, a compromised Runner holding a lease can mint tokens for the app's grant).
//   * only the one mailbox path /users/{mailboxAddress}/... is ever called (each segment escaped, the mailbox and tenant validated) (EI-C45);
//   * raw MIME through /messages/{id}/$value, so Graph uses the same MIME pipeline as IMAP; ids are immutable (Prefer: IdType="ImmutableId");
//   * the "processed" mark is the category Swyft-Processed (or Swyft-Refused), then an optional move; a 404 counts as done.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.AgentRunner.Infrastructure.EmailIntake;

/// <summary>Connects Graph mailboxes (only when enabled).</summary>
public sealed class GraphMailboxClientFactory : IMailboxClientFactory
{
    private readonly EmailIntakeOptions _options;
    private readonly MailboxTargetPolicy _policy;

    /// <summary>Creates the factory.</summary>
    /// <param name="options">The options (Graph section).</param>
    /// <param name="policy">The address policy.</param>
    public GraphMailboxClientFactory(EmailIntakeOptions options, MailboxTargetPolicy policy)
    {
        _options = options;
        _policy = policy;
    }

    /// <inheritdoc/>
    public bool Supports(string protocol) => protocol == MailboxProtocols.Graph && _options.Graph.Enabled;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Disabled: PROVIDER_DISABLED. Shape: tenantId, clientId and clientSecret present; tenantId a GUID or a domain name; the mailbox an address.
    /// 2. Base URLs must be https, except http to a loopback stub in Development.
    /// 3. Build the HttpClient (no redirects, no decompression, validated connect); obtain the token; return the client.
    /// </remarks>
    public async Task<IMailboxClient> ConnectAsync(MailboxTarget target, MailboxCredential credential, CancellationToken cancellationToken)
    {
        if (!_options.Graph.Enabled)
        {
            throw new MailboxException(MailboxErrorCodes.ProviderDisabled);
        }

        var tenant = credential.Get("tenantId");
        var clientId = credential.Get("clientId");
        var secret = credential.Get("clientSecret");
        if (string.IsNullOrEmpty(tenant) || string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(secret)
            || !Regex.IsMatch(tenant, "^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$") || !GraphMailboxClient.IsMailboxAddress(target.MailboxAddress))
        {
            throw new MailboxException(MailboxErrorCodes.SecretShapeInvalid);
        }

        var graphBase = CheckBase(_options.Graph.BaseUrl);
        var authorityBase = CheckBase(_options.Graph.AuthorityUrl);
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            ConnectCallback = ConnectValidatedAsync,
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["client_secret"] = secret,
                ["scope"] = "https://graph.microsoft.com/.default",
            });
            using var response = await GraphMailboxClient.SendWithRetryAsync(http, () => new HttpRequestMessage(HttpMethod.Post, new Uri(authorityBase, Uri.EscapeDataString(tenant) + "/oauth2/v2.0/token")) { Content = form }, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new MailboxException(MailboxErrorCodes.AuthFailed);
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var token = document.RootElement.TryGetProperty("access_token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (string.IsNullOrEmpty(token))
            {
                throw new MailboxException(MailboxErrorCodes.AuthFailed);
            }

            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            http.DefaultRequestHeaders.Add("Prefer", "IdType=\"ImmutableId\"");
            return new GraphMailboxClient(http, graphBase, target.MailboxAddress!);
        }
        catch (Exception ex) when (ex is not MailboxException and not OperationCanceledException)
        {
            http.Dispose();
            throw new MailboxException(ex is HttpRequestException ? MailboxErrorCodes.ConnectFailed : MailboxErrorCodes.ProtocolError);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }

    /// <summary>Validates a base URL: https, or http to loopback in Development; ends with a slash.</summary>
    private Uri CheckBase(string text)
    {
        if (!Uri.TryCreate(text.EndsWith('/') ? text : text + "/", UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new MailboxException(MailboxErrorCodes.ServerNotAllowed);
        }

        var loopbackDev = _policy.IsDevelopment && uri.IsLoopback;
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && loopbackDev))
        {
            throw new MailboxException(MailboxErrorCodes.TlsFailed);
        }

        return uri;
    }

    /// <summary>Resolves once and connects only to an allowed address (EI-C06 for Graph).</summary>
    private async ValueTask<Stream> ConnectValidatedAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal) ? new[] { literal } : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(a => !_policy.IsAddressAllowed(a, context.DnsEndPoint.Port)))
        {
            throw new HttpRequestException("address not allowed");
        }

        var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(addresses[0], context.DnsEndPoint.Port), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>A connected Graph mailbox.</summary>
internal sealed class GraphMailboxClient : IMailboxClient
{
    /// <summary>The processed category.</summary>
    public const string ProcessedCategory = "Swyft-Processed";

    /// <summary>The refused category.</summary>
    public const string RefusedCategory = "Swyft-Refused";

    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(120);

    private readonly HttpClient _http;
    private readonly Uri _base;
    private readonly string _mailbox;
    private string? _folder;
    private readonly Dictionary<string, MailboxMessageRef> _known = new(StringComparer.Ordinal);

    /// <summary>Wraps an authenticated client.</summary>
    public GraphMailboxClient(HttpClient http, Uri baseUri, string mailbox)
    {
        _http = http;
        _base = baseUri;
        _mailbox = mailbox;
    }

    /// <summary>True for a plausible mailbox address (no path, query or control characters).</summary>
    /// <param name="address">The address.</param>
    /// <returns>True when acceptable.</returns>
    public static bool IsMailboxAddress(string? address) =>
        !string.IsNullOrEmpty(address) && address.Length <= 320 && Regex.IsMatch(address, "^[A-Za-z0-9._%+'-]{1,64}@[A-Za-z0-9.-]{1,253}\\.[A-Za-z]{2,63}$");

    /// <summary>Sends a request; on 429 or 503 waits for Retry-After (at most 120 s) and retries once; a redirect is refused.</summary>
    /// <param name="http">The client.</param>
    /// <param name="build">Builds a fresh request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The response (caller disposes).</returns>
    public static async Task<HttpResponseMessage> SendWithRetryAsync(HttpClient http, Func<HttpRequestMessage> build, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = build();
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                response.Dispose();
                throw new MailboxException(MailboxErrorCodes.ProtocolError);
            }

            if ((status == 429 || status == 503) && attempt == 0)
            {
                var wait = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(1));
                response.Dispose();
                if (wait > MaxRetryAfter)
                {
                    throw new MailboxException(MailboxErrorCodes.Throttled);
                }

                await Task.Delay(wait < TimeSpan.Zero ? TimeSpan.Zero : wait, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (status is 429 or 503)
            {
                response.Dispose();
                throw new MailboxException(MailboxErrorCodes.Throttled);
            }

            return response;
        }
    }

    /// <inheritdoc/>
    public async Task<MailboxFolderState> OpenFolderAsync(string folder, CancellationToken cancellationToken)
    {
        if (IntakeRules.CheckFolder(folder) is not null)
        {
            throw new MailboxException(MailboxErrorCodes.FolderNotFound);
        }

        using var response = await GetAsync(MailboxPath("mailFolders/" + Uri.EscapeDataString(folder) + "?$select=id"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new MailboxException(MailboxErrorCodes.FolderNotFound);
        }

        EnsureOk(response);
        _folder = folder;
        return new MailboxFolderState(0, true, true);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: list the folder's messages oldest first with id, received time, categories and the size property; drop those already categorised; cap.</remarks>
    public async Task<IReadOnlyList<MailboxMessageRef>> ListNewAsync(long afterUid, int max, CancellationToken cancellationToken)
    {
        var folder = _folder ?? throw new MailboxException(MailboxErrorCodes.FolderNotFound);
        var query = "mailFolders/" + Uri.EscapeDataString(folder) + "/messages?$select=id,receivedDateTime,categories&$orderby=receivedDateTime%20asc&$top=" + Math.Clamp(max * 2, 1, 100)
            + "&$expand=singleValueExtendedProperties($filter=id%20eq%20'Integer%200x0E08')";
        using var response = await GetAsync(MailboxPath(query), cancellationToken).ConfigureAwait(false);
        EnsureOk(response);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var list = new List<MailboxMessageRef>();
        if (document.RootElement.TryGetProperty("value", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                if (string.IsNullOrEmpty(id) || id.Length > 400)
                {
                    continue;
                }

                var categories = item.TryGetProperty("categories", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().Select(x => x.GetString()).ToList() : new List<string?>();
                if (categories.Contains(ProcessedCategory) || categories.Contains(RefusedCategory))
                {
                    continue;
                }

                long size = 0;
                if (item.TryGetProperty("singleValueExtendedProperties", out var props) && props.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in props.EnumerateArray())
                    {
                        if (p.TryGetProperty("value", out var v) && long.TryParse(v.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                        {
                            size = parsed;
                        }
                    }
                }

                DateTimeOffset? received = item.TryGetProperty("receivedDateTime", out var r) && r.TryGetDateTimeOffset(out var dto) ? dto : null;
                var reference = new MailboxMessageRef(0, id, size, received);
                _known[id] = reference;
                list.Add(reference);
                if (list.Count >= max)
                {
                    break;
                }
            }
        }

        return list;
    }

    /// <inheritdoc/>
    public async Task<byte[]?> FetchRawAsync(MailboxMessageRef message, long maxBytes, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(MailboxPath("messages/" + Uri.EscapeDataString(message.ProviderMessageId ?? string.Empty) + "/$value"), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        EnsureOk(response);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            copy.Write(buffer, 0, read);
            if (copy.Length > maxBytes)
            {
                return null;
            }
        }

        return copy.Length == 0 ? null : copy.ToArray();
    }

    /// <inheritdoc/>
    public async Task MarkAsync(MailboxMessageRef message, MailboxMarkKind kind, string? moveFolder, CancellationToken cancellationToken)
    {
        var id = Uri.EscapeDataString(message.ProviderMessageId ?? string.Empty);
        var category = kind == MailboxMarkKind.Refused ? RefusedCategory : ProcessedCategory;
        var body = JsonSerializer.Serialize(new { categories = new[] { category } });
        using (var patch = await SendWithRetryAsync(_http, () => new HttpRequestMessage(HttpMethod.Patch, MailboxPath("messages/" + id)) { Content = new StringContent(body, Encoding.UTF8, "application/json") }, cancellationToken).ConfigureAwait(false))
        {
            if (patch.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }

            EnsureOk(patch);
        }

        if (moveFolder is not null)
        {
            var move = JsonSerializer.Serialize(new { destinationId = moveFolder });
            using var moved = await SendWithRetryAsync(_http, () => new HttpRequestMessage(HttpMethod.Post, MailboxPath("messages/" + id + "/move")) { Content = new StringContent(move, Encoding.UTF8, "application/json") }, cancellationToken).ConfigureAwait(false);
            if (moved.StatusCode != HttpStatusCode.NotFound)
            {
                EnsureOk(moved);
            }
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> ListFoldersAsync(int max, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(MailboxPath("mailFolders?$select=displayName&$top=" + Math.Clamp(max, 1, 200)), cancellationToken).ConfigureAwait(false);
        EnsureOk(response);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var names = new List<string>();
        if (document.RootElement.TryGetProperty("value", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var name = MailTextSanitizer.Header(item.TryGetProperty("displayName", out var n) ? n.GetString() : null, 255);
                if (IntakeRules.CheckFolder(name) is null && names.Count < max)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _http.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The one mailbox path: users/{escaped mailbox}/{relative}.</summary>
    private Uri MailboxPath(string relative) => new(_base, "users/" + Uri.EscapeDataString(_mailbox) + "/" + relative);

    /// <summary>GET with retry.</summary>
    private Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken cancellationToken) => SendWithRetryAsync(_http, () => new HttpRequestMessage(HttpMethod.Get, uri), cancellationToken);

    /// <summary>Maps a non-success status to a code.</summary>
    private static void EnsureOk(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw new MailboxException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? MailboxErrorCodes.AuthFailed : MailboxErrorCodes.ProtocolError);
    }
}
