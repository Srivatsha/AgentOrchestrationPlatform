// File: RunOutputRecordConfiguration.cs
// Maps RunOutputRecord onto the real execution.RunOutputs table. See
// RunInputRecordConfiguration.cs's header for why the relationship itself lives on the principal
// side (WorkflowRunRecordConfiguration.cs).

using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="RunOutputRecord"/>.</summary>
public sealed class RunOutputRecordConfiguration : IEntityTypeConfiguration<RunOutputRecord>
{
    /// <summary>Maps to <c>execution.RunOutputs</c>, keyed by the shared <c>RunId</c>.</summary>
    /// <param name="builder">The entity type builder EF Core provides for <see cref="RunOutputRecord"/>.</param>
    public void Configure(EntityTypeBuilder<RunOutputRecord> builder)
    {
        builder.ToTable("RunOutputs", "execution");
        builder.HasKey(x => x.RunId);
        builder.Property(x => x.OutputPayloadJson);
        builder.Property(x => x.ErrorCategory).HasMaxLength(50);
        builder.Property(x => x.ErrorDetail);
    }
}
