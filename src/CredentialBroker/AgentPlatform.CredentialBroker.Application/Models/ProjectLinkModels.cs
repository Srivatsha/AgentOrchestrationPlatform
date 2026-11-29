// File: ProjectLinkModels.cs
// The shapes of the Credential Broker's project connection link reads and decisions (build-project-connections D4, D9). Plain records with no behaviour: the reader fills them from rows, the
// ProjectLinkPolicy decides on them, and the lease services carry the decision (which pair to issue, and which link and revision it came from) into the lease record and the audit.
// A link's frozen pair is a pointer (target type and scope name) to a vault entry, never a secret; nothing here holds a username, a password or a vault path.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>What the Broker reads about the APPROVED revision of one live project link.</summary>
/// <param name="LinkId">The live link.</param>
/// <param name="RevisionId">The link's ApprovedRevisionId revision (the one runs use).</param>
/// <param name="DataScope">All or Selected.</param>
/// <param name="TargetType">The revision's frozen credential target type, or null when the link has no login.</param>
/// <param name="ScopeName">The revision's frozen credential scope name, or null when the link has no login.</param>
/// <param name="AssetExists">True when the Credential asset the revision names still exists in the tenant.</param>
/// <param name="AssetProjectId">The project of that asset, or null when it is shared (tenant-level) or absent.</param>
/// <param name="OperationKeys">The operation keys of a Selected revision (empty for All).</param>
/// <param name="AllowSend">build-send-email-step: the revision's separate "Send email" permission.</param>
public sealed record ProjectConnectionLinkFacts(
    Guid LinkId, Guid RevisionId, string DataScope, string? TargetType, string? ScopeName, bool AssetExists, Guid? AssetProjectId, IReadOnlyCollection<string> OperationKeys, bool AllowSend = false);

/// <summary>What the Broker reads about a frozen pair, for the provenance and replaced-login checks (SE-P01, SE-P07).</summary>
/// <param name="Registered">True when security.TenantCredentialScopes has a row of the tenant for the pair.</param>
/// <param name="RegisteredProjectId">The project the registry row was added for, or null for a tenant login.</param>
/// <param name="ReplacedOnConnection">True when the pair equals the pair of a Superseded or Discarded revision of the same connection.</param>
public sealed record LinkPairFacts(bool Registered, Guid? RegisteredProjectId, bool ReplacedOnConnection);

/// <summary>The outcome of the link decision for a lease that names a connection.</summary>
/// <param name="LinkId">The link whose revision decided the lease (null only for a ProjectNotLinked denial).</param>
/// <param name="RevisionId">The approved revision (null only for a ProjectNotLinked denial).</param>
/// <param name="IssuedScope">The pair to issue: the link revision's frozen pair (null on a denial).</param>
public sealed record ProjectLinkIssue(Guid? LinkId, Guid? RevisionId, CredentialScope? IssuedScope);
