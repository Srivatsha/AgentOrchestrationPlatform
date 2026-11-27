// File: CredentialAssetLinkedException.cs
// Added by build-project-connections D7. Thrown when a write would change or delete a Credential asset that a LIVE project link's Pending or Approved revision names: changing its pair or kind,
// replacing it by an asset of another type under the same name, or deleting it. The Credential Broker issues the frozen pair of the link revision, so the screen must never show a different
// login from the one runs use. The Gateway maps it to HTTP 409 with code CREDENTIAL_ASSET_LINKED and the connection NAMES (never a pair, vault path or secret name).

namespace AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>Thrown when a Credential asset is used by a project link and the write would change what it points to, or delete it.</summary>
public sealed class CredentialAssetLinkedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="connectionNames">The names of the connections whose project links use the asset (may be empty when only a historical revision refers to it).</param>
    public CredentialAssetLinkedException(IReadOnlyList<string> connectionNames)
        : base(connectionNames.Count > 0
            ? "This login is used by project links to: " + string.Join(", ", connectionNames) + ". Change or remove those links first."
            : "This login is referred to by project links. Change or remove those links first.")
    {
        ConnectionNames = connectionNames;
    }

    /// <summary>Gets the names of the connections that use the asset.</summary>
    public IReadOnlyList<string> ConnectionNames { get; }
}
