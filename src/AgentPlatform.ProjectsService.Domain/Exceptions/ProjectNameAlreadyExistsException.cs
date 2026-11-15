// File: ProjectNameAlreadyExistsException.cs
// Translates a UNIQUE constraint violation on projects.Projects' UQ_Projects_Tenant_Name
// (data-model-specification.md §4.1) into a clean domain exception, raised by
// EfProjectStore.InsertAsync when SaveChangesAsync fails with that specific constraint - the real
// database constraint remains the actual backstop (never pre-checked-then-trusted, which would
// reopen the same race a read-then-write pattern always does), this exception only makes the
// resulting failure legible to IProjectService.CreateAsync's caller instead of a raw
// DbUpdateException.

namespace AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>Thrown when creating a project whose name is already taken within the same tenant.</summary>
public sealed class ProjectNameAlreadyExistsException : Exception
{
    /// <summary>The machine-readable code every name-collision response carries (the same for projects and workflows).</summary>
    public const string ErrorCode = "name_not_available";

    /// <summary>
    /// The ONLY text a caller is shown for a name collision. Names are unique per tenant, so a precise message ("a project named X
    /// exists", its id, which project) would let a caller learn that a project they cannot reach uses a name. This says nothing
    /// about where the clash is. The detailed <see cref="Exception.Message"/> stays in server logs only.
    /// </summary>
    public const string PublicMessage = "That name is not available. Choose a different name.";

    /// <summary>The tenant the name collided within.</summary>
    public Guid TenantId { get; }

    /// <summary>The colliding name.</summary>
    public string Name { get; }

    /// <summary>Creates the exception for the given tenant/name collision.</summary>
    /// <param name="tenantId">The tenant the name collided within.</param>
    /// <param name="name">The colliding project name.</param>
    /// <param name="innerException">The underlying constraint-violation exception, for diagnostics.</param>
    public ProjectNameAlreadyExistsException(Guid tenantId, string name, Exception? innerException = null)
        : base($"A project named '{name}' already exists in tenant '{tenantId}'.", innerException)
    {
        TenantId = tenantId;
        Name = name;
    }
}
