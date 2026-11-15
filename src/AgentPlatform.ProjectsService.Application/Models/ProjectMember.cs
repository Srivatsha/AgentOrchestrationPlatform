// File: ProjectMember.cs
// The read/write-side DTO for one projects.ProjectMembers row - the exact return element type
// component-technical-specification.md §15 names for IProjectMembershipService.ListMembersAsync.
// No separate Domain entity exists for this shape: a membership row has no state machine or
// invariant beyond "PersonaRoleId references an existing tenancy.Roles row" (enforced by the real
// FK, not application code), so a thin record is the honest shape here rather than a Domain
// aggregate with no real behavior.

namespace AgentPlatform.ProjectsService.Application.Models;

/// <summary>One user's membership grant on a project.</summary>
/// <param name="ProjectId">The project this grant applies to.</param>
/// <param name="UserId">The granted user.</param>
/// <param name="PersonaRoleId">The persona (an existing <c>tenancy.Roles.RoleId</c>) this grant
/// carries - never a project-local role of its own; see
/// component-technical-specification.md §15's LSP/DIP notes and this chunk's own Do-not list.</param>
/// <param name="AddedAt">When this grant was added (or last re-granted, for an upsert of an
/// existing member's persona).</param>
/// <param name="DisplayName">The member's display name from the user directory, resolved server-side within the tenant;
/// filled by the list read only (null on a write-side value, or when the user has no directory row in the tenant).
/// Email is deliberately NOT carried: the directory is name-only and the member list is readable by every project member.</param>
public sealed record ProjectMember(Guid ProjectId, Guid UserId, Guid PersonaRoleId, DateTimeOffset AddedAt, string? DisplayName = null);
