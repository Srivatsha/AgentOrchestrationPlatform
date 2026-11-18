// File: RunInputRecordConfiguration.cs
// Maps RunInputRecord onto the real execution.RunInputs table. The 1:1 relationship itself is
// configured from the principal side in WorkflowRunRecordConfiguration.cs; this file only
// configures RunInputRecord's own table/column shape.

using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="RunInputRecord"/>.</summary>
public sealed class RunInputRecordConfiguration : IEntityTypeConfiguration<RunInputRecord>
{
    /// <summary>Maps to <c>execution.RunInputs</c>, keyed by the shared <c>RunId</c>.</summary>
    /// <param name="builder">The entity type builder EF Core provides for <see cref="RunInputRecord"/>.</param>
    public void Configure(EntityTypeBuilder<RunInputRecord> builder)
    {
        builder.ToTable("RunInputs", "execution");
        builder.HasKey(x => x.RunId);
        builder.Property(x => x.InputPayloadJson).IsRequired();
    }
}
