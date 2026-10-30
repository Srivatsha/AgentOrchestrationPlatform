// File: ProjectSummary.cs
// The read-side shape returned by IProjectReader - component-technical-specification.md §15 names
// the return type but not its fields; shaped to carry exactly what a scoping caller (another
// service validating a ProjectId, or Console's project picker) needs, without exposing anything
// write-path-only.

namespace AgentPlatform.ProjectsService.Application.Models;

/// <summary>A read-only projection of one <c>projects.Projects</c> row.</summary>
/// <param name="ProjectId">The project's identity.</param>
/// <param name="TenantId">The owning tenant - always equal to the caller's own ambient tenant,
/// since <see cref="Interfaces.IProjectReader"/> never returns a row outside it.</param>
/// <param name="Name">The project's display name.</param>
/// <param name="Description">An optional free-text description.</param>
/// <param name="StatusCode">The current lifecycle state's <c>ref.ProjectStatusCodes.Code</c> value
/// ("Active" or "Archived").</param>
/// <param name="CreatedBy">The creating user's id.</param>
/// <param name="CreatedAt">When the project was created.</param>
public sealed record ProjectSummary(
    Guid ProjectId,
    Guid TenantId,
    string Name,
    string? Description,
    string StatusCode,
    Guid CreatedBy,
    DateTimeOffset CreatedAt);
