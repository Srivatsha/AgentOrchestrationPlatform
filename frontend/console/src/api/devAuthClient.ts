/**
 * File: devAuthClient.ts
 * Thin wrapper around the real `POST /api/v1/dev-auth/token` endpoint. Not part of
 * `IWorkflowRunReadClient`/`IApprovalClient` (it isn't in §1's contract -- it's this environment's
 * stand-in for a real IdP login screen) so it lives alongside them rather than inside either.
 */
import { apiFetch } from './httpClient';
import type { DevTokenRequest, DevTokenResponse } from './types';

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
