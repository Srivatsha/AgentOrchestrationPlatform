// File: devAuthClient.ts
// Thin client for the Gateway's own dev-only token issuer (POST /api/v1/dev-auth/token - see
// AgentPlatform.WebApiGateway.Api/Auth/DevTokenIssuer.cs's own header for the placeholder-pending-
// a-real-IdP context this chunk never changes). Studio needs SOME bearer token to call the
// connector-catalog endpoint (Authorize-protected) - this is the same dev-only issuer
// build-console-ui's own Console session bootstrap is expected to use, not a second auth scheme
// invented for Studio alone.

import { WEB_API_GATEWAY_BASE_URL } from './config';

/** A minted dev session - just enough to call Authorize-protected Gateway endpoints locally. */
export interface DevSession {
  readonly accessToken: string;
  readonly expiresAtUtc: string;
}

/**
 * Requests a dev-only bearer token for the given identity/role.
 *
 * Steps:
 * 1. POST the three claim values (userId/tenantId/role) to the Gateway's dev-auth endpoint.
 * 2. Throw with the response status on a non-OK result - callers surface this as a connection
 *    error in the UI rather than silently proceeding with no token.
 */
export async function issueDevToken(userId: string, tenantId: string, role: string): Promise<DevSession> {
  const response = await fetch(`${WEB_API_GATEWAY_BASE_URL}/api/v1/dev-auth/token`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ userId, tenantId, role }),
  });

  if (!response.ok) {
    throw new Error(`Dev-auth token request failed: HTTP ${response.status}`);
  }

  const body = (await response.json()) as { accessToken: string; expiresAtUtc: string };
  return { accessToken: body.accessToken, expiresAtUtc: body.expiresAtUtc };
}
