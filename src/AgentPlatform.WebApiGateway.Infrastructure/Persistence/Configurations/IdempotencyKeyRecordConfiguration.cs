// File: IdempotencyKeyRecordConfiguration.cs
// Maps IdempotencyKeyRecord onto the real execution.IdempotencyKeys table
// (0013_Execution_IdempotencyKeys.sql) - the composite primary key here IS the concurrency guard
// IIdempotencyStore.SaveAsync's own doc comment describes (insert-first, never read-then-write).

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Configurations;

/// <summary>EF Core mapping for <see cref="IdempotencyKeyRecord"/>.</summary>
public sealed class IdempotencyKeyRecordConfiguration : IEntityTypeConfiguration<IdempotencyKeyRecord>
{
    /// <summary>
    /// Maps to <c>execution.IdempotencyKeys</c>, with the composite (TenantId, Endpoint,
    /// IdempotencyKey) primary key matching the migration script exactly.
    /// </summary>
    /// <param name="builder">The entity type builder EF Core provides for <see cref="IdempotencyKeyRecord"/>.</param>
    public void Configure(EntityTypeBuilder<IdempotencyKeyRecord> builder)
    {
        builder.ToTable("IdempotencyKeys", "execution");
        builder.HasKey(x => new { x.TenantId, x.Endpoint, x.IdempotencyKey });

        builder.Property(x => x.TenantId)
            .HasConversion(id => id.Value, value => new TenantId(value))
            .IsRequired();

        builder.Property(x => x.Endpoint).HasMaxLength(200).IsRequired();
        builder.Property(x => x.IdempotencyKey).HasMaxLength(200).IsRequired();
        builder.Property(x => x.RequestBodyHash).HasColumnType("binary(32)").IsRequired();
        builder.Property(x => x.ResponseStatusCode).IsRequired();
        builder.Property(x => x.ResponseBodyJson);
        builder.Property(x => x.CreatedAt).IsRequired();
    }
}
