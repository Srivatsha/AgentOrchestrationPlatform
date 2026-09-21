// File: ContentHash.cs
// Wraps the SHA-256 digest stored in registry.WorkflowVersions.ContentHash (BINARY(32)). Its own
// type - rather than a bare byte[] - because value equality on a byte array requires custom
// comparison logic (Array.Equals compares references, not contents) and this is exactly the
// comparison IWorkflowDefinitionStore.SaveDraftAsync's no-op check depends on: "if it matches the
// current draft's hash, no-op and return the existing version."

using System.Security.Cryptography;

namespace AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value SHA-256 content hash of a serialized workflow graph document.
/// </summary>
public sealed class ContentHash : IEquatable<ContentHash>
{
    /// <summary>The raw 32-byte SHA-256 digest.</summary>
    public IReadOnlyList<byte> Bytes { get; }

    /// <summary>
    /// Wraps a precomputed 32-byte SHA-256 digest, typically one just read back from
    /// <c>registry.WorkflowVersions.ContentHash</c>.
    /// </summary>
    /// <param name="bytes">Exactly 32 bytes.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="bytes"/> is not exactly 32
    /// bytes long - anything else could not have come from a real SHA-256 digest.</exception>
    public ContentHash(byte[] bytes)
    {
        if (bytes.Length != 32)
        {
            throw new ArgumentException("A SHA-256 content hash must be exactly 32 bytes.", nameof(bytes));
        }

        Bytes = Array.AsReadOnly((byte[])bytes.Clone());
    }

    /// <summary>
    /// Computes the SHA-256 content hash of a graph document's canonical serialized form.
    /// </summary>
    /// <param name="canonicalGraphJson">The exact string that will be persisted as
    /// <c>registry.WorkflowVersions.GraphDocument</c> - hashing must happen over this same
    /// representation so two calls with logically-identical graphs produce the same hash only
    /// when their serialized form is also identical (stable key ordering is the mapper's job,
    /// not this method's).</param>
    /// <returns>The computed <see cref="ContentHash"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. UTF-8 encode the canonical JSON string.
    /// 2. Run it through SHA-256.
    /// 3. Wrap the resulting 32-byte digest.
    /// </remarks>
    public static ContentHash Compute(string canonicalGraphJson)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(canonicalGraphJson);
        var digest = SHA256.HashData(bytes);
        return new ContentHash(digest);
    }

    /// <inheritdoc />
    public bool Equals(ContentHash? other) => other is not null && Bytes.SequenceEqual(other.Bytes);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ContentHash);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var b in Bytes)
        {
            hash.Add(b);
        }

        return hash.ToHashCode();
    }

    /// <summary>Returns the lowercase hex string form of the digest, for logging/diagnostics.</summary>
    public override string ToString() => Convert.ToHexString(Bytes.ToArray()).ToLowerInvariant();
}
