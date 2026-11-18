// File: SecretValue.cs
// A secret read from a vault, with the metadata a consumer needs to reason about rotation. The material is held privately and reachable ONLY
// through Reveal / RevealBytes, so it can not be serialised by accident (the public properties are metadata only), and ToString() is always
// redacted so string interpolation, logging and debugger displays never show it.

using System.Diagnostics;
using System.Text;

namespace AgentPlatform.Secrets.Domain;

/// <summary>An immutable secret value with version and rotation metadata.</summary>
[DebuggerDisplay("SecretValue [redacted], version {Version}")]
public sealed class SecretValue
{
    private readonly byte[] _bytes;

    /// <summary>Creates a value from bytes (the array is copied).</summary>
    /// <param name="bytes">The secret material.</param>
    /// <param name="version">The vault's version label (opaque, never parsed).</param>
    /// <param name="retrievedAt">When the platform read it.</param>
    /// <param name="rotatedAt">When this version was created in the vault, when the vault says.</param>
    /// <param name="expiresAt">When the vault says this version expires, if it does.</param>
    public SecretValue(byte[] bytes, string version, DateTimeOffset retrievedAt, DateTimeOffset? rotatedAt = null, DateTimeOffset? expiresAt = null)
    {
        _bytes = (byte[])bytes.Clone();
        Version = version;
        RetrievedAt = retrievedAt;
        RotatedAt = rotatedAt;
        ExpiresAt = expiresAt;
    }

    /// <summary>Creates a value from UTF-8 text.</summary>
    /// <param name="text">The secret text.</param>
    /// <param name="version">The version label.</param>
    /// <param name="retrievedAt">When the platform read it.</param>
    /// <param name="rotatedAt">When this version was created, if known.</param>
    /// <param name="expiresAt">When this version expires, if known.</param>
    public SecretValue(string text, string version, DateTimeOffset retrievedAt, DateTimeOffset? rotatedAt = null, DateTimeOffset? expiresAt = null)
        : this(Encoding.UTF8.GetBytes(text), version, retrievedAt, rotatedAt, expiresAt)
    {
    }

    /// <summary>Gets the vault's version label of this value.</summary>
    public string Version { get; }

    /// <summary>Gets when the platform read this value.</summary>
    public DateTimeOffset RetrievedAt { get; }

    /// <summary>Gets when this version was created in the vault, when known.</summary>
    public DateTimeOffset? RotatedAt { get; }

    /// <summary>Gets when the vault says this version expires, when it does.</summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>Returns the secret as UTF-8 text. Callers must not log or persist it.</summary>
    /// <returns>The secret text.</returns>
    public string Reveal() => Encoding.UTF8.GetString(_bytes);

    /// <summary>Returns a copy of the secret bytes. Callers should zero the copy after use.</summary>
    /// <returns>A new array.</returns>
    public byte[] RevealBytes() => (byte[])_bytes.Clone();

    /// <summary>Returns a fixed redacted marker, never the value.</summary>
    /// <returns>The marker text.</returns>
    public override string ToString() => "[redacted secret]";
}
