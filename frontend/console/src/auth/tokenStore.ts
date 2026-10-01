/**
 * File: tokenStore.ts
 * The one place the access token lives: an in-memory module-level variable, never
 * `localStorage`/`sessionStorage` (per this chunk's Definition of Done -- a token in storage
 * survives an XSS payload long after the tab that fetched it closes; a module-level variable
 * dies with the page). `AuthContext` is the only writer; the HTTP client layer is the only
 * reader outside `AuthContext` itself, so a component never touches a raw token directly.
 */

let currentToken: string | null = null;

/** Returns the current access token, or `null` if no one is signed in. */
export function getToken(): string | null {
  return currentToken;
}

/** Stores a freshly issued access token in memory. Called only by `AuthContext` on sign-in. */
export function setToken(token: string | null): void {
  currentToken = token;
}

/** Clears the in-memory token. Called only by `AuthContext` on sign-out. */
export function clearToken(): void {
  currentToken = null;
}
