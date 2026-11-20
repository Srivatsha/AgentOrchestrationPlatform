// File: MailboxPorts.cs
// The mailbox ports of email intake (threat model 5.4, 5.7): IMailboxClient is the ONE seam both protocols sit behind (IMAP in the MailKit adapter, Microsoft
// Graph in Infrastructure with a hand-built HttpClient), IMailboxClientFactory connects one (TLS, bound host, validated addresses: the adapter's job), and
// IMailParser turns raw MIME into the neutral ParsedMail under the MIME caps. MailboxCredential holds leased vault material for ONE cycle and clears it on Dispose
// (residual R-E6: .NET strings cannot be wiped; the lifetime is one cycle scope). MailboxException carries a fixed code, never server text (EI-C11).

using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>Where a mailbox lives (the Active revision's details; never from a request).</summary>
/// <param name="Protocol">imap or graph.</param>
/// <param name="Server">The IMAP server name (IMAP), or null for Graph.</param>
/// <param name="Port">The IMAP port (IMAP), or 443 for Graph.</param>
/// <param name="Security">implicitTls or startTls (IMAP), or null.</param>
/// <param name="MailboxAddress">The Graph mailbox (an identifier, not a secret), or null for IMAP.</param>
public sealed record MailboxTarget(string Protocol, string? Server, int Port, string? Security, string? MailboxAddress);

/// <summary>Leased mailbox material for one cycle. Cleared on dispose.</summary>
public sealed class MailboxCredential : IDisposable
{
    private readonly Dictionary<string, string> _fields;

    /// <summary>Creates the credential from validated fields (shape already checked, EI-C02).</summary>
    /// <param name="fields">The fields (copied).</param>
    public MailboxCredential(IReadOnlyDictionary<string, string> fields) => _fields = new Dictionary<string, string>(fields, StringComparer.Ordinal);

    /// <summary>Reads a field, or null after dispose or when absent.</summary>
    /// <param name="name">The field name (username, password, tenantId, clientId, clientSecret).</param>
    /// <returns>The value.</returns>
    public string? Get(string name) => _fields.TryGetValue(name, out var value) ? value : null;

    /// <summary>Clears the material.</summary>
    public void Dispose() => _fields.Clear();

    /// <summary>Never prints material.</summary>
    /// <returns>A fixed text.</returns>
    public override string ToString() => "MailboxCredential(redacted)";
}

/// <summary>The state of an opened folder.</summary>
/// <param name="UidValidity">The folder's UIDVALIDITY (0 for Graph).</param>
/// <param name="KeywordsSupported">True when the server accepts custom keywords (PERMANENTFLAGS contains \*).</param>
/// <param name="MoveSupported">True when the server supports MOVE.</param>
public sealed record MailboxFolderState(long UidValidity, bool KeywordsSupported, bool MoveSupported);

/// <summary>One message the server reports as new.</summary>
/// <param name="Uid">The IMAP UID (0 for Graph).</param>
/// <param name="ProviderMessageId">The Graph immutable id, or null for IMAP.</param>
/// <param name="SizeBytes">The server-reported size (RFC822.SIZE).</param>
/// <param name="ReceivedAt">The server's internal date, or null.</param>
public sealed record MailboxMessageRef(long Uid, string? ProviderMessageId, long SizeBytes, DateTimeOffset? ReceivedAt);

/// <summary>What to set on the server after a message is settled.</summary>
public enum MailboxMarkKind
{
    /// <summary>$SwyftProcessed.</summary>
    Processed = 0,

    /// <summary>$SwyftRefused.</summary>
    Refused = 1,
}

/// <summary>A mailbox failure with a fixed code (never server text).</summary>
public sealed class MailboxException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The code (MailboxErrorCodes).</param>
    public MailboxException(string code)
        : base("Mailbox operation failed: " + code) => Code = code;

    /// <summary>The fixed code.</summary>
    public string Code { get; }
}

/// <summary>The fixed mailbox error codes.</summary>
public static class MailboxErrorCodes
{
    /// <summary>The server or port is refused by a fixed protection (metadata or link-local address, loopback outside Development, the platform's own endpoint, or an invalid name or port).</summary>
    public const string ServerNotAllowed = "SERVER_NOT_ALLOWED";

    /// <summary>The name resolved to a private or reserved address.</summary>
    public const string AddressNotAllowed = "ADDRESS_NOT_ALLOWED";

    /// <summary>DNS resolution failed.</summary>
    public const string DnsFailed = "DNS_FAILED";

    /// <summary>The TCP connection failed or timed out.</summary>
    public const string ConnectFailed = "CONNECT_FAILED";

    /// <summary>TLS failed (certificate, protocol, STARTTLS not offered).</summary>
    public const string TlsFailed = "TLS_FAILED";

    /// <summary>Authentication failed.</summary>
    public const string AuthFailed = "AUTH_FAILED";

    /// <summary>No safe authentication mechanism.</summary>
    public const string NoSafeMechanism = "NO_SAFE_MECHANISM";

    /// <summary>The folder does not exist or cannot be opened.</summary>
    public const string FolderNotFound = "FOLDER_NOT_FOUND";

    /// <summary>Keyword mode needs a server that accepts custom keywords.</summary>
    public const string KeywordsNotSupported = "KEYWORDS_NOT_SUPPORTED";

    /// <summary>A protocol error.</summary>
    public const string ProtocolError = "PROTOCOL_ERROR";

    /// <summary>The operation timed out.</summary>
    public const string Timeout = "TIMEOUT";

    /// <summary>The credential shape was wrong.</summary>
    public const string SecretShapeInvalid = "SECRET_SHAPE_INVALID";

    /// <summary>The provider is disabled (Graph off by default).</summary>
    public const string ProviderDisabled = "PROVIDER_DISABLED";

    /// <summary>The server asked to slow down beyond the cap.</summary>
    public const string Throttled = "THROTTLED";
}

/// <summary>A connected mailbox (one cycle; disposed at cycle end).</summary>
public interface IMailboxClient : IAsyncDisposable
{
    /// <summary>Opens a folder read-write (IMAP SELECT) without changing any \Seen flag.</summary>
    /// <param name="folder">The folder name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The folder state.</returns>
    Task<MailboxFolderState> OpenFolderAsync(string folder, CancellationToken cancellationToken);

    /// <summary>Lists messages with a UID above the watermark that carry neither intake keyword, oldest first, at most <paramref name="max"/>.</summary>
    /// <param name="afterUid">The watermark.</param>
    /// <param name="max">The maximum.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The messages.</returns>
    Task<IReadOnlyList<MailboxMessageRef>> ListNewAsync(long afterUid, int max, CancellationToken cancellationToken);

    /// <summary>Downloads the raw message (BODY.PEEK[]) through a counting stream.</summary>
    /// <param name="message">The message.</param>
    /// <param name="maxBytes">The cap.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The raw bytes, or null when the message is larger than the cap or no longer exists.</returns>
    Task<byte[]?> FetchRawAsync(MailboxMessageRef message, long maxBytes, CancellationToken cancellationToken);

    /// <summary>Sets the intake keyword, then optionally moves the message. Idempotent: a message that no longer exists counts as done.</summary>
    /// <param name="message">The message.</param>
    /// <param name="kind">Processed or Refused.</param>
    /// <param name="moveFolder">The folder to move to, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task MarkAsync(MailboxMessageRef message, MailboxMarkKind kind, string? moveFolder, CancellationToken cancellationToken);

    /// <summary>Lists folder names (sanitised, at most <paramref name="max"/>).</summary>
    /// <param name="max">The maximum.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The names.</returns>
    Task<IReadOnlyList<string>> ListFoldersAsync(int max, CancellationToken cancellationToken);
}

/// <summary>Connects a mailbox client for one protocol.</summary>
public interface IMailboxClientFactory
{
    /// <summary>True when this factory serves the protocol.</summary>
    /// <param name="protocol">imap or graph.</param>
    /// <returns>True when served.</returns>
    bool Supports(string protocol);

    /// <summary>Connects and authenticates.</summary>
    /// <param name="target">The target (from the Active revision).</param>
    /// <param name="credential">The leased material.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The connected client.</returns>
    /// <exception cref="MailboxException">With a fixed code on any failure.</exception>
    Task<IMailboxClient> ConnectAsync(MailboxTarget target, MailboxCredential credential, CancellationToken cancellationToken);
}

/// <summary>Parses raw MIME into the neutral shape under the caps (EI-C18, EI-C19, EI-C28, EI-C47).</summary>
public interface IMailParser
{
    /// <summary>Parses one message.</summary>
    /// <param name="raw">The raw bytes.</param>
    /// <param name="cancellationToken">Cancellation (the 30 s deadline is applied inside).</param>
    /// <returns>The parsed message or a refusal code.</returns>
    Task<MailParseResult> ParseAsync(byte[] raw, CancellationToken cancellationToken);
}
