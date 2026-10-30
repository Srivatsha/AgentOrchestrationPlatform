// File: ProjectStatus.cs
// In-process mirror of ref.ProjectStatusCodes (data-model-specification.md §4.1: "Active",
// "Archived" - StatusId 1/2 respectively, seeded by
// 0014_Projects_SchemaAndTables.sql). A categorical value backed by a real ref.* table, never a
// bare string/enum invented ad hoc - the numeric codes here exist purely to round-trip the
// TINYINT column efficiently; ref.ProjectStatusCodes remains the single source of truth for the
// code/description pairing.

namespace AgentPlatform.ProjectsService.Domain.Enums;

/// <summary>A project's lifecycle state. Archiving is the only transition past Active - see
/// IProjectService.ArchiveAsync's remarks for why there is no reverse transition and no further
/// state beyond Archived.</summary>
public enum ProjectStatus : byte
{
    /// <summary>Visible in the default "active projects" list. The only state a brand-new project is created in.</summary>
    Active = 1,

    /// <summary>Hidden from the default list; every workflow/queue/asset row referencing this
    /// project remains untouched and queryable. Terminal - archiving is a one-way door.</summary>
    Archived = 2,
}

/// <summary>Conversions between <see cref="ProjectStatus"/> and <c>ref.ProjectStatusCodes.StatusId</c>.</summary>
public static class ProjectStatusExtensions
{
    /// <summary>Returns the <c>ref.ProjectStatusCodes.StatusId</c> this status round-trips to.</summary>
    /// <param name="status">The status to convert.</param>
    public static byte ToStatusId(this ProjectStatus status) => (byte)status;

    /// <summary>
    /// Parses a <c>ref.ProjectStatusCodes.StatusId</c> value read back from the database into its
    /// <see cref="ProjectStatus"/>.
    /// </summary>
    /// <param name="statusId">The raw TINYINT value read from <c>projects.Projects.StatusId</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown for any value not seeded in
    /// <c>ref.ProjectStatusCodes</c> - this would mean the application and schema have drifted
    /// out of sync, which must fail loudly rather than silently default.</exception>
    public static ProjectStatus ParseStatusId(byte statusId) => statusId switch
    {
        1 => ProjectStatus.Active,
        2 => ProjectStatus.Archived,
        _ => throw new ArgumentOutOfRangeException(nameof(statusId), statusId, "Unrecognized ref.ProjectStatusCodes.StatusId."),
    };
}
