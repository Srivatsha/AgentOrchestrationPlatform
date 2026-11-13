// File: ProviderKeyAssociatedData.cs
// The canonical associated-data bytes bound into every AES-GCM encryption of a provider key. Binding the
// key id, tenant, project (or empty for a tenant default) and provider means a ciphertext copied to
// another row, project, tenant or provider fails authentication on decrypt. Fields are written
// length-prefixed UTF-8 so no two different tuples can produce the same bytes.

using System.Text;

namespace AgentPlatform.LlmGateway.Domain.Keys;

/// <summary>Builds the associated data for provider-key encryption.</summary>
public static class ProviderKeyAssociatedData
{
    /// <summary>A version tag so the format can change without ambiguity.</summary>
    private const string FormatTag = "llmkey.v1";

    /// <summary>Builds the canonical bytes for one key row.</summary>
    /// <param name="providerKeyId">The row's opaque key id.</param>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="projectId">The owning project, or null for the tenant default.</param>
    /// <param name="providerId">The provider the key is for.</param>
    /// <returns>The bytes: the format tag, then the four fields, each with a 4-byte big-endian length prefix (project empty when null).</returns>
    public static byte[] Build(Guid providerKeyId, Guid tenantId, Guid? projectId, string providerId)
    {
        using var stream = new MemoryStream();
        Write(stream, FormatTag);
        Write(stream, providerKeyId.ToString("D"));
        Write(stream, tenantId.ToString("D"));
        Write(stream, projectId?.ToString("D") ?? string.Empty);
        Write(stream, providerId);
        return stream.ToArray();
    }

    /// <summary>Writes one length-prefixed UTF-8 field.</summary>
    private static void Write(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        stream.Write(new[] { (byte)(bytes.Length >> 24), (byte)(bytes.Length >> 16), (byte)(bytes.Length >> 8), (byte)bytes.Length });
        stream.Write(bytes);
    }
}
