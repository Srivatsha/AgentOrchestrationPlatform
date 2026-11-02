/**
 * File: sessionClient.ts
 * Thin wrapper around the real `GET /api/v1/session/me` endpoint (`SessionController.cs`) -- added
 * to fix a real reported UX bug: `AppShell.tsx`'s top-bar chrome was rendering the signed-in
 * user's raw `userId`/`tenantId` GUIDs verbatim instead of a human-readable name. Not part of
 * `IApprovalClient`/`IWorkflowRunReadClient` (it isn't in the component-technical-specification's
 * §1 contract -- it exists purely for Console's own chrome), so it lives alongside
 * `devAuthClient.ts` rather than inside either of those.
 */
import { apiFetch } from './httpClient';

/** Response body for `GET /api/v1/session/me`, matching `SessionProfileHttpResponse` exactly. */
export interface SessionProfileResponse {
  tenantName: string | null;
  userDisplayName: string | null;
}

/**
 * Resolves the signed-in caller's own tenant name and display name.
 * @returns The resolved names (either may be `null` if that row could not be found server-side --
 * see `SessionController.Me`'s own doc comment for why that is an honest 200, not a 404/500), or
 * throws `ApiError` (e.g. 401 if the token is missing/expired).
 */
export function getSessionProfile(): Promise<SessionProfileResponse> {
  return apiFetch<SessionProfileResponse>('/api/v1/session/me');
}
