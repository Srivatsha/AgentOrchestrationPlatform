// File: AgentRuntimeDbContext.cs
// The one EF Core DbContext this component owns, scoped deliberately narrow: it maps only
// security.SessionRecordingIndex, the single table this chunk's own SKILL.md names as "the
// pointer table this writes to." It does NOT map execution.RunHistory,
// security.CredentialAuditLog, or any other table another component owns - this component only
// ever writes its own rows here, and reads nothing else, matching the Do-not-list discipline
// every other Tier 2 chunk's ledger entry has already established (e.g. build-credential-broker
// reading, never writing, registry.CredentialScopeDeclarations).

namespace AgentPlatform.AgentRuntime.Infrastructure.Persistence;

using AgentPlatform.AgentRuntime.Infrastructure.Persistence.Entities;

using Microsoft.EntityFrameworkCore;

/// <summary>EF Core context mapping this component's one owned table, <c>security.SessionRecordingIndex</c>.</summary>
public sealed class AgentRuntimeDbContext : DbContext
{
    /// <summary>Creates the context from EF Core's standard options pattern.</summary>
    /// <param name="options">Connection/provider options, configured at the composition root.</param>
    public AgentRuntimeDbContext(DbContextOptions<AgentRuntimeDbContext> options)
        : base(options)
    {
    }

    /// <summary>The real, shared <c>security.SessionRecordingIndex</c> table.</summary>
    public DbSet<SessionRecordingIndexRecord> SessionRecordingIndex => Set<SessionRecordingIndexRecord>();

    /// <summary>
    /// Maps <see cref="SessionRecordingIndexRecord"/> onto the real table shape from
    /// data-model-specification.md §4.5.
    /// </summary>
    /// <param name="modelBuilder">The EF Core model builder.</param>
    /// <remarks>
    /// Steps:
    /// 1. Map the entity to security.SessionRecordingIndex explicitly (schema-qualified, since
    ///    EF Core's default would otherwise assume dbo).
    /// 2. Mark SessionRecordingId as the primary key.
    /// 3. Constrain NodeId/TargetType/StoragePath lengths to match the real column definitions,
    ///    so a too-long value fails fast client-side rather than as a raw SqlException.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SessionRecordingIndexRecord>(entity =>
        {
            entity.ToTable("SessionRecordingIndex", schema: "security");
            entity.HasKey(e => e.SessionRecordingId);
            entity.Property(e => e.NodeId).HasMaxLength(100).IsRequired();
            entity.Property(e => e.TargetType).HasMaxLength(50).IsRequired();
            entity.Property(e => e.StoragePath).HasMaxLength(500).IsRequired();
        });
    }
}
