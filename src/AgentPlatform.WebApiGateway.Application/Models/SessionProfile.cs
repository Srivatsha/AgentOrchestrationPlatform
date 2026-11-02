// File: SessionProfile.cs
// Added to fix a real reported UX bug: Console's top-bar chrome (AppShell.tsx) was rendering the
// signed-in user's raw tenancy.Users.UserId GUID and the raw tenancy.Tenants.TenantId GUID
// verbatim, instead of a human-readable name. This is the result shape ISessionProfileReader
// resolves "who am I, in human terms" into - deliberately just the two display strings Console's
// chrome needs, nothing else (this is not a general-purpose tenant/user directory).

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>
/// The current caller's own human-readable tenant/display names, as resolved from
/// <c>tenancy.Tenants</c>/<c>tenancy.Users</c> strictly by the authenticated caller's own ids -
/// see <see cref="AgentPlatform.WebApiGateway.Application.Interfaces.ISessionProfileReader"/>.
/// </summary>
/// <param name="TenantName"><c>tenancy.Tenants.Name</c> for the caller's own tenant, or
/// <c>null</c> if that row could not be found (an orphaned/inconsistent FK, not a normal
/// outcome - the caller only ever has a tenant id because a real row exists).</param>
/// <param name="UserDisplayName"><c>tenancy.Users.DisplayName</c> for the caller's own user, or
/// <c>null</c> for the same reason.</param>
public sealed record SessionProfile(string? TenantName, string? UserDisplayName);
