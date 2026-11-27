// File: ILinkLoginCheckTargetReader.cs
// build-project-connections-b, slice L2: the Runner's own read of what a claimed LinkLoginCheck job is about to check. The job row names a link revision (connectors.ProjectConnectionLinkRevisions);
// that revision's frozen credential pair is IMMUTABLE and is the login the check connects with. The reader returns the pair only when the job is still eligible: it is a Running LinkLoginCheck
// job of the tenant, on the connection's ACTIVE revision (the Active pointer, connection not archived), whose link revision belongs to a link of THIS connection in the same tenant, is Pending or
// Approved, has a pair, and whose link is not removed. Anything else is null (nothing connects). It returns no secret: only ids and the pointer (target type and scope name) to a vault entry.
// The Runner reads it twice (before the login is resolved and after the check) so the evidence hash is stored only when both reads agree.

namespace AgentPlatform.RelationalEngine.Application.Details;

/// <summary>The login a link login check job examines: the link revision and its frozen pair.</summary>
/// <param name="LinkId">The link.</param>
/// <param name="LinkRevisionId">The link revision whose frozen login is checked.</param>
/// <param name="TargetType">The frozen credential target type.</param>
/// <param name="ScopeName">The frozen credential scope name (a label, not a secret).</param>
public sealed record LinkLoginCheckTarget(Guid LinkId, Guid LinkRevisionId, string TargetType, string ScopeName);

/// <summary>Reads the login target of a claimed LinkLoginCheck job.</summary>
public interface ILinkLoginCheckTargetReader
{
    /// <summary>Reads the link revision's pair for a Running LinkLoginCheck job; null when the job is not (or no longer) eligible.</summary>
    /// <param name="tenantId">The job's tenant.</param>
    /// <param name="connectionId">The job's connection.</param>
    /// <param name="revisionId">The job's connection revision (must be the connection's Active revision).</param>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The target, or null.</returns>
    Task<LinkLoginCheckTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid jobId, CancellationToken cancellationToken);
}
