/**
 * File: devAuthClient.ts
 * Thin wrapper around the real dev-auth endpoints (`token`, `switch-tenant`, `users`). Not part of
 * `IWorkflowRunReadClient`/`IApprovalClient` (it isn't in §1's contract -- it's this environment's
 * stand-in for a real IdP login screen) so it lives alongside them rather than inside either.
 */
import { apiFetch } from './httpClient';
import type { DevTokenRequest, DevTokenResponse, DevUser, SwitchTenantRequest } from './types';

/**
 * Requests a dev-issued access token for the given identity.
 * @param request The user and tenant to stamp into the token (identity only).
 * @returns The signed token and its expiry.
 * @remarks
 * Steps:
 * 1. POST the request body verbatim to `/api/v1/dev-auth/token` (proxied to the real gateway).
 * 2. Return the parsed `{ accessToken, expiresAtUtc }` response, or throw `ApiError` (e.g. 404 if
 *    the dev issuer is disabled in this environment, 400 for a malformed identity).
 */
export async function issueDevToken(request: DevTokenRequest): Promise<DevTokenResponse> {
  return apiFetch<DevTokenResponse>('/api/v1/dev-auth/token', { method: 'POST', body: request });
}

/**
 * Asks the dev issuer for a fresh token acting in another tenant the caller belongs to.
 * @param request The target tenant (the caller is taken from the current bearer token).
 * @returns The new signed token and its expiry, or throws `ApiError` (404 for a tenant the caller is not a member of, or when dev endpoints are off).
 */
export async function switchDevTenant(request: SwitchTenantRequest): Promise<DevTokenResponse> {
  return apiFetch<DevTokenResponse>('/api/v1/dev-auth/switch-tenant', { method: 'POST', body: request });
}

/**
 * Lists the dev sign-in users with their tenants by name (anonymous, development only).
 * @returns The users, each with display name, email and tenants; an absent list yields an empty array.
 */
export async function listDevUsers(): Promise<DevUser[]> {
  const body = await apiFetch<{ users?: DevUser[] }>('/api/v1/dev-auth/users');
  return Array.isArray(body.users) ? body.users : [];
}
