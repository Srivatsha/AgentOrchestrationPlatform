// File: ArtifactContracts.cs
// HTTP shapes of the artifact routes (build-connector-framework D10). No field here carries key material, a storage key or a path: an artifact is
// identified only by its id, and the download filename is derived from that id alone.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Response of GET /api/v1/artifacts/{id}: metadata of a readable artifact (Committed, not expired, in a project the caller can reach).</summary>
/// <param name="ArtifactId">The artifact.</param>
/// <param name="RunId">The run that produced it.</param>
/// <param name="ProjectId">The run's project, or null for a project-less run (then only a tenant Admin can read it).</param>
/// <param name="RecordCount">Number of records in the stored document.</param>
/// <param name="SizeBytes">Size of the stored document (plaintext bytes).</param>
/// <param name="CreatedAt">When it was written (UTC).</param>
/// <param name="ExpiresAt">When it stops being readable (UTC): the earlier of its expiry and the tenant's current retention.</param>
public sealed record ArtifactHttpResponse(Guid ArtifactId, Guid RunId, Guid? ProjectId, int RecordCount, long SizeBytes, DateTime CreatedAt, DateTime ExpiresAt);

/// <summary>Response and body of GET and PUT /api/v1/artifacts/settings: the tenant's artifact retention.</summary>
/// <param name="RetentionDays">Days an artifact is kept, 1 to 365 (30 until an Admin sets it). Lowering it applies to artifacts that already exist.</param>
public sealed record ArtifactSettingsHttpDto(int RetentionDays);
