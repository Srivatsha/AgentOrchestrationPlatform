/**
 * File: jwt.ts
 * A client-side-only JWT payload decoder. This is NOT a verification step -- the signature is
 * never checked here, because the only thing that matters trust-wise is the server's own
 * validation on every request; this decode exists purely so the UI can read the `tenant_id`/
 * `sub`/`exp` identity claims the gateway put in the token it issued. A token carries identity only;
 * what a user may do comes from `GET /api/v1/session/me`, never from a token claim. Every write action still re-validates server-side regardless of what this
 * decode says (see `src/features/auth/RouteGuard.tsx`'s own header).
 */

/** The claims this app reads out of an access token, matching what `DevTokenIssuer` stamps in. */
export interface DecodedClaims {
  sub: string;
  tenant_id: string;
  exp: number;
}

/**
 * Decodes the payload segment of a JWT without verifying its signature.
 * @param token The raw `accessToken` string.
 * @returns The decoded claims.
 * @throws {Error} If the token is not a well-formed three-segment JWT or its payload isn't JSON.
 * @remarks
 * Steps:
 * 1. Split the token on `.` and take the middle (payload) segment.
 * 2. Base64url-decode it (replacing URL-safe characters before using `atob`).
 * 3. Parse the resulting string as JSON and return it as `DecodedClaims`.
 */
export function decodeJwtPayload(token: string): DecodedClaims {
  const segments = token.split('.');
  if (segments.length !== 3) {
    throw new Error('Malformed access token.');
  }
  const base64 = segments[1].replace(/-/g, '+').replace(/_/g, '/');
  const padded = base64.padEnd(base64.length + ((4 - (base64.length % 4)) % 4), '=');
  const json = atob(padded);
  return JSON.parse(json) as DecodedClaims;
}
