// File: ImapMailboxClient.cs
// The IMAP side of the IMailboxClient seam (threat model 5.4; controls EI-C06, EI-C08, EI-C09, EI-C10, EI-C11, EI-C32), on MailKit (Lite). Connect sequence:
//   1. MailboxTargetPolicy.CheckServer (fixed protections; no server or port list: retired 2026-11-20); the caller has already put the destination to ICredentialHostPolicy before the lease.
//   2. DNS is resolved ONCE; EVERY address must pass the shared classifier (a mixed answer is refused as a rebinding signal); a Socket is connected to the first
//      address under a 30 s budget and handed to MailKit, which therefore never resolves the name again (EI-C06).
//   3. SslOnConnect (implicit) or StartTls (MANDATORY: MailKit refuses to continue if STARTTLS is not offered); never StartTlsWhenAvailable or Auto. TLS 1.2 or
//      1.3; revocation checked; the certificate callback accepts only SslPolicyErrors.None, or the Development pin for a loopback connection (EI-C08). After
//      connect, IsSecure must be true or nothing is sent (EI-C09).
//   4. NTLM, GSSAPI, KERBEROS and ANONYMOUS are removed before authenticating (EI-C10). No ProtocolLogger is ever constructed (EI-C11).
//   5. SELECT the folder; search UID > watermark NOT KEYWORD $SwyftProcessed NOT KEYWORD $SwyftRefused; summaries (UID, RFC822.SIZE, INTERNALDATE) first; raw
//      bodies through a partial BODY.PEEK[]<0.max+1> fetch, so a server cannot push more than the cap and \Seen is untouched (EI-C32).
//   6. Marks: STORE +FLAGS.SILENT (keyword), then optional UID MOVE; a UID that no longer exists counts as done.
// Every MailKit exception is mapped to a fixed code by MailboxErrorMapper; server text is never logged or returned.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;

namespace AgentPlatform.EmailIntake.MailKit;

/// <summary>Connects IMAP mailboxes.</summary>
public sealed class ImapMailboxClientFactory : IMailboxClientFactory
{
    /// <summary>The mechanisms removed before authenticating (EI-C10).</summary>
    public static readonly IReadOnlyList<string> RemovedMechanisms = new[] { "NTLM", "GSSAPI", "KERBEROS", "ANONYMOUS", "XOAUTH2", "OAUTHBEARER" };

    private static readonly TimeSpan ConnectBudget = TimeSpan.FromSeconds(30);

    private readonly MailboxTargetPolicy _policy;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;

    /// <summary>Creates the factory.</summary>
    /// <param name="policy">The operator and address policy.</param>
    /// <param name="resolve">DNS resolution (tests replace it to simulate rebinding); Dns.GetHostAddressesAsync when null.</param>
    public ImapMailboxClientFactory(MailboxTargetPolicy policy, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        _policy = policy;
        _resolve = resolve ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));
    }

    /// <inheritdoc/>
    public bool Supports(string protocol) => protocol == MailboxProtocols.Imap;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Credential shape: username and password present (the source already enforced the exact shape).
    /// 2. Server and port pass the fixed protections; resolve and validate every address; connect a socket to the first.
    /// 3. Build the ImapClient (no logger), TLS settings and callback; connect over the socket with the mandatory security option; require IsSecure.
    /// 4. Remove the ambient-identity mechanisms; authenticate with a NetworkCredential scoped to this call.
    /// 5. Any failure (cancellation included) disposes the client and the socket before the exception leaves.
    /// </remarks>
    public async Task<IMailboxClient> ConnectAsync(MailboxTarget target, MailboxCredential credential, CancellationToken cancellationToken)
    {
        var user = credential.Get("username");
        var password = credential.Get("password");
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
        {
            throw new MailboxException(MailboxErrorCodes.SecretShapeInvalid);
        }

        if (_policy.CheckServer(target.Server, target.Port, target.Security) is { } refusal)
        {
            throw new MailboxException(refusal);
        }

        var host = target.Server!.Trim().TrimEnd('.');
        var (socket, address) = await ConnectSocketAsync(host, target.Port, cancellationToken).ConfigureAwait(false);
        var client = new ImapClient();
        try
        {
            client.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
            client.CheckCertificateRevocation = true;
            client.Timeout = (int)ConnectBudget.TotalMilliseconds;
            client.ServerCertificateValidationCallback = MailboxTlsPolicy.CreateCallback(_policy, address);
            var options = target.Security == MailboxSecurityModes.StartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect;
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                budget.CancelAfter(ConnectBudget);
                await client.ConnectAsync(socket, host, target.Port, options, budget.Token).ConfigureAwait(false);
            }

            if (!client.IsSecure)
            {
                throw new MailboxException(MailboxErrorCodes.TlsFailed);
            }

            foreach (var mechanism in RemovedMechanisms)
            {
                client.AuthenticationMechanisms.Remove(mechanism);
            }

            await client.AuthenticateAsync(new NetworkCredential(user, password), cancellationToken).ConfigureAwait(false);
            return new ImapMailboxClient(client);
        }
        catch (Exception ex)
        {
            // EI-R08: the client and the socket are disposed on EVERY failure, a caller cancellation included; only then is the cancellation re-thrown as is.
            client.Dispose();
            socket.Dispose();
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw ex as MailboxException ?? new MailboxException(MailboxErrorMapper.Map(ex));
        }
    }

    /// <summary>Resolves once, validates every address, connects to the first (EI-C06).</summary>
    /// <returns>The connected socket and the address.</returns>
    /// <remarks>
    /// Steps:
    /// 1. An IP literal is used as is; a name is resolved once (failure: DNS_FAILED).
    /// 2. No address, or ANY address the policy refuses: ADDRESS_NOT_ALLOWED (mixed public and private answers are a rebinding signal).
    /// 3. Connect a TCP socket to the first address within 30 s (failure: CONNECT_FAILED).
    /// </remarks>
    internal async Task<(Socket Socket, IPAddress Address)> ConnectSocketAsync(string host, int port, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            addresses = new[] { literal };
        }
        else
        {
            try
            {
                addresses = await _resolve(host, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException)
            {
                throw new MailboxException(MailboxErrorCodes.DnsFailed);
            }
        }

        if (addresses.Length == 0 || addresses.Any(a => !_policy.IsAddressAllowed(a, port)))
        {
            throw new MailboxException(MailboxErrorCodes.AddressNotAllowed);
        }

        var address = addresses[0];
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ConnectBudget);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), budget.Token).ConfigureAwait(false);
            return (socket, address);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            socket.Dispose();
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new MailboxException(MailboxErrorCodes.ConnectFailed);
        }
    }
}

/// <summary>The TLS certificate rule (EI-C08).</summary>
public static class MailboxTlsPolicy
{
    /// <summary>Builds the validation callback for one connection.</summary>
    /// <param name="policy">The policy.</param>
    /// <param name="connected">The address the socket is connected to.</param>
    /// <returns>A callback that accepts only a clean chain, or the Development pin on loopback.</returns>
    public static RemoteCertificateValidationCallback CreateCallback(MailboxTargetPolicy policy, IPAddress connected)
    {
        var pinApplies = policy.PinApplies(connected);
        var pin = policy.Options.Development.PinnedSpkiSha256?.Trim().ToLowerInvariant();
        return (_, certificate, _, errors) =>
        {
            if (errors == SslPolicyErrors.None)
            {
                return true;
            }

            return pinApplies && certificate is not null && string.Equals(SpkiSha256(certificate), pin, StringComparison.Ordinal);
        };
    }

    /// <summary>The SHA-256 (hex, lower case) of a certificate's SubjectPublicKeyInfo.</summary>
    /// <param name="certificate">The certificate.</param>
    /// <returns>The digest.</returns>
    public static string SpkiSha256(X509Certificate certificate)
    {
        using var cert = new X509Certificate2(certificate);
        var spki = cert.PublicKey.ExportSubjectPublicKeyInfo();
        return Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant();
    }
}

/// <summary>Maps adapter exceptions to fixed codes (EI-C11). Never reads Exception.Message.</summary>
public static class MailboxErrorMapper
{
    /// <summary>Maps an exception.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>A MailboxErrorCodes value.</returns>
    public static string Map(Exception exception) => exception switch
    {
        MailboxException m => m.Code,
        SslHandshakeException => MailboxErrorCodes.TlsFailed,
        System.Security.Authentication.AuthenticationException => MailboxErrorCodes.TlsFailed,
        NotSupportedException => MailboxErrorCodes.TlsFailed,
        global::MailKit.Security.AuthenticationException => MailboxErrorCodes.AuthFailed,
        FolderNotFoundException => MailboxErrorCodes.FolderNotFound,
        SocketException => MailboxErrorCodes.ConnectFailed,
        OperationCanceledException or TimeoutException => MailboxErrorCodes.Timeout,
        ImapProtocolException or ImapCommandException or ProtocolException or ServiceNotConnectedException or ServiceNotAuthenticatedException => MailboxErrorCodes.ProtocolError,
        IOException => MailboxErrorCodes.ConnectFailed,
        _ => MailboxErrorCodes.ProtocolError,
    };
}

/// <summary>A connected, authenticated IMAP mailbox.</summary>
internal sealed class ImapMailboxClient : IMailboxClient
{
    private readonly ImapClient _client;
    private IMailFolder? _folder;

    /// <summary>Wraps a connected client.</summary>
    /// <param name="client">The client.</param>
    public ImapMailboxClient(ImapClient client) => _client = client;

    /// <inheritdoc/>
    /// <remarks>Steps: get the folder (no creation), open it read-write, report UIDVALIDITY, PERMANENTFLAGS \* and the MOVE capability.</remarks>
    public async Task<MailboxFolderState> OpenFolderAsync(string folder, CancellationToken cancellationToken)
    {
        try
        {
            if (IntakeRules.CheckFolder(folder) is not null)
            {
                throw new MailboxException(MailboxErrorCodes.FolderNotFound);
            }

            var opened = await _client.GetFolderAsync(folder, cancellationToken).ConfigureAwait(false);
            await opened.OpenAsync(FolderAccess.ReadWrite, cancellationToken).ConfigureAwait(false);
            _folder = opened;
            var keywords = opened.PermanentFlags.HasFlag(MessageFlags.UserDefined);
            return new MailboxFolderState(opened.UidValidity, keywords, _client.Capabilities.HasFlag(ImapCapabilities.Move));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw ex as MailboxException ?? new MailboxException(MailboxErrorMapper.Map(ex));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. UID SEARCH (watermark+1):* NOT KEYWORD processed NOT KEYWORD refused (an empty result, or "n:*" returning the last message, is filtered by UID > watermark).
    /// 2. Oldest first, at most max; fetch UID, RFC822.SIZE and INTERNALDATE for those.
    /// </remarks>
    public async Task<IReadOnlyList<MailboxMessageRef>> ListNewAsync(long afterUid, int max, CancellationToken cancellationToken)
    {
        var folder = RequireFolder();
        try
        {
            var start = new UniqueId((uint)Math.Min(afterUid + 1, uint.MaxValue));
            var query = SearchQuery.Uids(new UniqueIdRange(start, UniqueId.MaxValue))
                .And(SearchQuery.NotKeyword(IntakeKeywords.Processed))
                .And(SearchQuery.NotKeyword(IntakeKeywords.Refused));
            var uids = (await folder.SearchAsync(query, cancellationToken).ConfigureAwait(false))
                .Where(u => u.Id > afterUid)
                .OrderBy(u => u.Id)
                .Take(max)
                .ToList();
            if (uids.Count == 0)
            {
                return Array.Empty<MailboxMessageRef>();
            }

            var summaries = await folder.FetchAsync(uids, MessageSummaryItems.UniqueId | MessageSummaryItems.Size | MessageSummaryItems.InternalDate, cancellationToken).ConfigureAwait(false);
            return summaries
                .Where(s => s.UniqueId.IsValid)
                .OrderBy(s => s.UniqueId.Id)
                .Select(s => new MailboxMessageRef(s.UniqueId.Id, null, s.Size ?? 0, s.InternalDate))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MailboxException(MailboxErrorMapper.Map(ex));
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: partial BODY.PEEK[]&lt;0.max+1&gt;; more than max bytes back means too large (null); a missing message is null too.</remarks>
    public async Task<byte[]?> FetchRawAsync(MailboxMessageRef message, long maxBytes, CancellationToken cancellationToken)
    {
        var folder = RequireFolder();
        try
        {
            var count = (int)Math.Min(maxBytes + 1, int.MaxValue);
            using var stream = await folder.GetStreamAsync(new UniqueId((uint)message.Uid), 0, count, cancellationToken).ConfigureAwait(false);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            if (copy.Length > maxBytes)
            {
                return null;
            }

            return copy.Length == 0 ? null : copy.ToArray();
        }
        catch (MessageNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MailboxException(MailboxErrorMapper.Map(ex));
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: STORE +FLAGS.SILENT with the keyword; then UID MOVE when a folder is given; a message that is gone counts as done.</remarks>
    public async Task MarkAsync(MailboxMessageRef message, MailboxMarkKind kind, string? moveFolder, CancellationToken cancellationToken)
    {
        var folder = RequireFolder();
        var uid = new UniqueId((uint)message.Uid);
        var keyword = kind == MailboxMarkKind.Refused ? IntakeKeywords.Refused : IntakeKeywords.Processed;
        try
        {
            var request = new StoreFlagsRequest(StoreAction.Add, MessageFlags.None) { Silent = true };
            request.Keywords.Add(keyword);
            await folder.StoreAsync(uid, request, cancellationToken).ConfigureAwait(false);
            if (moveFolder is not null)
            {
                var destination = await _client.GetFolderAsync(moveFolder, cancellationToken).ConfigureAwait(false);
                await folder.MoveToAsync(uid, destination, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (MessageNotFoundException)
        {
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MailboxException(MailboxErrorMapper.Map(ex));
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: list every folder of the personal namespace (not only subscribed), sanitise names, drop invalid ones, cap.</remarks>
    public async Task<IReadOnlyList<string>> ListFoldersAsync(int max, CancellationToken cancellationToken)
    {
        try
        {
            var ns = _client.PersonalNamespaces.Count > 0 ? _client.PersonalNamespaces[0] : new FolderNamespace('/', string.Empty);
            var folders = await _client.GetFoldersAsync(ns, false, cancellationToken).ConfigureAwait(false);
            var names = new List<string> { "INBOX" };
            foreach (var f in folders)
            {
                var name = MailTextSanitizer.Header(f.FullName, 255);
                if (IntakeRules.CheckFolder(name) is null && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }

                if (names.Count >= max)
                {
                    break;
                }
            }

            return names;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new MailboxException(MailboxErrorMapper.Map(ex));
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _client.DisconnectAsync(true, budget.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Closing is best effort; the socket is disposed below.
        }
        finally
        {
            _client.Dispose();
        }
    }

    /// <summary>The opened folder.</summary>
    private IMailFolder RequireFolder() => _folder ?? throw new MailboxException(MailboxErrorCodes.FolderNotFound);
}
