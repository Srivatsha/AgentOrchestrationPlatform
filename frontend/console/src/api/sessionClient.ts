/**
 * File: sessionClient.ts
 * Thin wrapper around the real `GET /api/v1/session/me` endpoint (`SessionController.cs`). It
 * returns the caller's display names (for the shell chrome) and the permission codes their
 * database personas grant (for Console guards, nav and buttons; UX only, the server re-checks
 * every call). Not part of `IApprovalClient`/`IWorkflowRunReadClient`, so it lives alongside
 * `devAuthClient.ts`.
 */
import { apiFetch } from './httpClient';
import type { TenantMembership } from './types';

/** Response body for `GET /api/v1/session/me`, matching `SessionProfileHttpResponse` exactly. */
export interface SessionProfileResponse {
  tenantName: string | null;
  userDisplayName: string | null;
  /** Permission codes the caller holds through database personas (for example the run-start permission). */
  permissionCodes: string[];
}

/**
 * Resolves the signed-in caller's own tenant name, display name and permission codes.
 * @returns The resolved profile (a name may be `null` if that row could not be found server-side),
 * with `permissionCodes` always an array (an older server that omits it yields an empty list, which
 * fails closed), or throws `ApiError` (e.g. 401 if the token is missing/expired).
 */
export async function getSessionProfile(): Promise<SessionProfileResponse> {
  const body = await apiFetch<Partial<SessionProfileResponse>>('/api/v1/session/me');
  return {
    tenantName: body.tenantName ?? null,
    userDisplayName: body.userDisplayName ?? null,
    permissionCodes: Array.isArray(body.permissionCodes) ? body.permissionCodes : [],
  };
}

/**
 * Lists the tenants the signed-in caller belongs to, with their personas in each.
 * @returns The memberships ordered by tenant name (the current one flagged `isCurrent`); an absent list yields an empty array.
 */
export async function getTenantMemberships(): Promise<TenantMembership[]> {
  const body = await apiFetch<{ tenants?: TenantMembership[] }>('/api/v1/session/tenants');
  return Array.isArray(body.tenants) ? body.tenants : [];
}
