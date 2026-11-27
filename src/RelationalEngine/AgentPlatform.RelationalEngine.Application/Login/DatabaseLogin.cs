// File: DatabaseLogin.cs
// The login the engine connects with (threat model R36, R39, R45) and the redaction guarantees around it.
//   * A SEALED CLASS, not a record: a record generates ToString and PrintMembers that would print every member, a class does not.
//   * ToString returns a fixed text; [DebuggerDisplay] shows the same text; a System.Text.Json converter THROWS on write and read, so serialising
//     it (an accidental structured log, a step detail, a DTF payload) fails loudly instead of leaking; it is not [Serializable].
//   * There is no member that returns the password as a string. The password (a SQL login, later, from the Broker) is held in a PINNED char buffer
//     and is handed only to the SqlServer adapter through UsePassword, which exposes it as a ReadOnlySpan<char> for the length of one call so the
//     adapter can build a read-only SqlCredential (never a "Password=" connection-string fragment). Dispose zeroes the buffer.
//   * IntegratedSecurity carries no password at all.
// UserName is exposed because the adapter needs it to build the credential; it is never logged (R39) and the converter blocks serialisation.
// BoundServer (W32): the normalised server (host and port, as DatabaseServerKey.For writes it) a vault-delivered login was leased FOR. The Broker source sets it;
// the SqlServer adapter refuses (LOGIN_HOST_MISMATCH) when it differs from the server the details name, so a SQL login is never used against a server it was not bound to.
// It is not a secret (a server name) and it is the only thing besides the user name and the length that a login exposes.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentPlatform.RelationalEngine.Application.Login;

/// <summary>How a login authenticates.</summary>
public enum DatabaseLoginKind
{
    /// <summary>Windows integrated security (Development only); no password exists.</summary>
    IntegratedSecurity = 0,

    /// <summary>A SQL login with a user name and a password.</summary>
    SqlPassword = 1
}

/// <summary>Receives the password as a span for the duration of one call.</summary>
/// <typeparam name="TResult">What the consumer returns (never the span or a string copy of it).</typeparam>
/// <param name="password">The password characters; valid only inside the call.</param>
/// <returns>The consumer's result.</returns>
public delegate TResult PasswordConsumer<out TResult>(ReadOnlySpan<char> password);

/// <summary>A database login that cannot print or serialise its secret.</summary>
[DebuggerDisplay("[database-login redacted]")]
[JsonConverter(typeof(DatabaseLoginJsonConverter))]
public sealed class DatabaseLogin : IDisposable
{
    /// <summary>The fixed text every textual form of a login produces.</summary>
    public const string RedactedText = "[database-login redacted]";

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly char[]? _password;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly string? _userName;

    private bool _disposed;
    private Action? _release;

    private DatabaseLogin(DatabaseLoginKind kind, string? userName, char[]? password, string credentialVersion, string? boundServer)
    {
        Kind = kind;
        _userName = userName;
        _password = password;
        CredentialVersion = credentialVersion;
        BoundServer = boundServer;
    }

    /// <summary>The normalised server this login is bound to (for example "sql01:1433", written by DatabaseServerKey.For), or null when the login is not server-bound (integrated security, Development only).</summary>
    public string? BoundServer { get; }

    /// <summary>How this login authenticates.</summary>
    public DatabaseLoginKind Kind { get; }

    /// <summary>An opaque stamp that changes when the credential rotates (so a future pool partition can include it); never derived from the secret.</summary>
    public string CredentialVersion { get; }

    /// <summary>The user name of a SQL login, or null for integrated security. Never log it (R39).</summary>
    public string? UserName => _disposed ? throw new ObjectDisposedException(nameof(DatabaseLogin)) : _userName;

    /// <summary>Number of password characters (0 for integrated security); the length is not a secret the engine needs to hide.</summary>
    public int PasswordLength => _password?.Length ?? 0;

    /// <summary>Creates an integrated-security login (Development only; the source decides when that is allowed).</summary>
    /// <returns>A login with no user name and no password.</returns>
    public static DatabaseLogin IntegratedSecurity() => new(DatabaseLoginKind.IntegratedSecurity, null, null, "integrated", null);

    /// <summary>Creates a SQL login; the password is copied into a pinned buffer and the caller's span is not retained.</summary>
    /// <param name="userName">The SQL login name.</param>
    /// <param name="password">The password characters (copied).</param>
    /// <param name="credentialVersion">An opaque rotation stamp.</param>
    /// <param name="boundServer">The normalised server the login was leased for (W32), or null for a login that is not server-bound.</param>
    /// <param name="release">Runs once when the login is disposed, after the buffer is zeroed (the Broker source revokes its lease here, W30); it must not throw. Null for none.</param>
    /// <returns>The login; dispose it to zero the buffer and run the release.</returns>
    /// <param name="deliveredScopeName">The credential scope name the Broker lease reports it issued (a link check binding, R3), or null when the source did not report one.</param>
    /// <param name="deliveredLinkRevisionId">The link revision the Broker lease reports it issued for, or null.</param>
    public static DatabaseLogin SqlPassword(string userName, ReadOnlySpan<char> password, string credentialVersion, string? boundServer = null, Action? release = null, string? deliveredScopeName = null, Guid? deliveredLinkRevisionId = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(userName);
        var buffer = GC.AllocateArray<char>(password.Length, pinned: true);
        password.CopyTo(buffer);
        return new DatabaseLogin(DatabaseLoginKind.SqlPassword, userName, buffer, credentialVersion, boundServer) { _release = release, DeliveredScopeName = deliveredScopeName, DeliveredLinkRevisionId = deliveredLinkRevisionId };
    }

    private string? DeliveredScopeName { get; init; }

    /// <summary>Gets whether the lease said it delivered exactly this scope name (R3 binding). The name itself is not exposed, so no member returns a string a log could print.</summary>
    /// <param name="scopeName">The scope name to compare.</param>
    /// <returns>True when a scope was reported and it equals <paramref name="scopeName"/> (ordinal).</returns>
    public bool DeliveredScopeIs(string scopeName) => DeliveredScopeName is not null && string.Equals(DeliveredScopeName, scopeName, StringComparison.Ordinal);

    /// <summary>The link revision id the lease said it delivered for, or null when none was reported.</summary>
    public Guid? DeliveredLinkRevisionId { get; init; }

    /// <summary>Hands the password to a consumer as a span for the length of the call.</summary>
    /// <typeparam name="TResult">The consumer's result type.</typeparam>
    /// <param name="consumer">The consumer; it must not keep the span or copy it into a string.</param>
    /// <returns>Whatever the consumer returns.</returns>
    /// <exception cref="ObjectDisposedException">The login was disposed (its buffer is zeroed).</exception>
    public TResult UsePassword<TResult>(PasswordConsumer<TResult> consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return consumer(_password is null ? ReadOnlySpan<char>.Empty : _password);
    }

    /// <summary>Zeroes the password buffer and runs the release callback once; the login is unusable afterwards.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_password is not null)
        {
            CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(_password.AsSpan()));
        }

        var release = _release;
        _release = null;
        release?.Invoke();
    }

    /// <summary>Returns the fixed redacted text; never a member value.</summary>
    /// <returns><see cref="RedactedText"/>.</returns>
    public override string ToString() => RedactedText;
}

/// <summary>A converter that refuses to serialise or read a login, so a secret can never reach JSON by accident.</summary>
public sealed class DatabaseLoginJsonConverter : JsonConverter<DatabaseLogin>
{
    /// <summary>Always throws: a login is never read from JSON.</summary>
    /// <param name="reader">Unused.</param>
    /// <param name="typeToConvert">Unused.</param>
    /// <param name="options">Unused.</param>
    /// <returns>Never returns.</returns>
    public override DatabaseLogin Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("A database login cannot be deserialised.");

    /// <summary>Always throws: a login is never written to JSON.</summary>
    /// <param name="writer">Unused.</param>
    /// <param name="value">Unused.</param>
    /// <param name="options">Unused.</param>
    public override void Write(Utf8JsonWriter writer, DatabaseLogin value, JsonSerializerOptions options) =>
        throw new NotSupportedException("A database login cannot be serialised.");
}
