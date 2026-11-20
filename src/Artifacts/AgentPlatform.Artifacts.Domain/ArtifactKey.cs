// File: ArtifactKey.cs
// The one name an artifact object has in any backend (build-connector-framework D8, C37). It is a value object with NO string
// constructor: it can only be built from Guid values, so no node id, tool name, column name, user text or model output can ever
// reach a storage path or an S3 key. The step segment is the Guid form of the node id (NodeKey.FromNodeId, computed by the caller),
// never the raw node id. Every segment is a Guid in "D" format, lower case: letters, digits and hyphens only, so a key can neither
// traverse a folder nor widen an S3 prefix.
//
//   tenant/{tenantId}/project/{projectId|none}/run/{runId}/step/{nodeKey}/{artifactId}.bin
//
// A backend prepends its own configured prefix (operator configuration, validated at start) and enforces containment.

namespace AgentPlatform.Artifacts.Domain;

/// <summary>The backend-neutral relative name of one artifact object, built only from validated Guid values.</summary>
public sealed record ArtifactKey
{
    private ArtifactKey(string relativePath) => RelativePath = relativePath;

    /// <summary>The relative path with forward slashes and no leading slash, for example <c>tenant/.../x.bin</c>.</summary>
    public string RelativePath { get; }

    /// <summary>Builds the key of one artifact.</summary>
    /// <param name="tenantId">The artifact's tenant, from the run's own records.</param>
    /// <param name="projectId">The run's project, or null for a project-less run (the segment is the literal <c>none</c>).</param>
    /// <param name="runId">The run.</param>
    /// <param name="nodeKey">The Guid form of the node id (never the raw node id).</param>
    /// <param name="artifactId">The artifact id.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentException">When a required Guid is empty.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an empty tenant, run, node key or artifact id (an unset value must never become a shared path).
    /// 2. Format every segment as a lower-case "D" Guid; the project segment is "none" when there is no project.
    /// </remarks>
    public static ArtifactKey From(Guid tenantId, Guid? projectId, Guid runId, Guid nodeKey, Guid artifactId)
    {
        if (tenantId == Guid.Empty || runId == Guid.Empty || nodeKey == Guid.Empty || artifactId == Guid.Empty || projectId == Guid.Empty)
        {
            throw new ArgumentException("Every artifact key segment must be a non-empty Guid.");
        }

        var project = projectId is { } p ? p.ToString("D") : "none";
        return new ArtifactKey($"tenant/{tenantId:D}/project/{project}/run/{runId:D}/step/{nodeKey:D}/{artifactId:D}.bin");
    }

    /// <summary>Builds the key of an email attachment owned by an intake message (build-email-intake Q1): <c>tenant/{t}/project/{p}/intake/{messageId}/{artifactId}.bin</c>.</summary>
    /// <param name="tenantId">The tenant, from the intake's own row.</param>
    /// <param name="projectId">The intake's project (an intake always has one).</param>
    /// <param name="messageId">The intake message.</param>
    /// <param name="artifactId">The artifact id.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentException">When a Guid is empty or the project is missing.</exception>
    /// <remarks>Steps: refuse any empty segment (and a missing project); format every segment as a lower-case "D" Guid.</remarks>
    public static ArtifactKey ForIntake(Guid tenantId, Guid? projectId, Guid messageId, Guid artifactId)
    {
        if (tenantId == Guid.Empty || projectId is null || projectId == Guid.Empty || messageId == Guid.Empty || artifactId == Guid.Empty)
        {
            throw new ArgumentException("Every artifact key segment must be a non-empty Guid.");
        }

        return new ArtifactKey($"tenant/{tenantId:D}/project/{projectId.Value:D}/intake/{messageId:D}/{artifactId:D}.bin");
    }

    /// <inheritdoc/>
    public override string ToString() => RelativePath;
}
