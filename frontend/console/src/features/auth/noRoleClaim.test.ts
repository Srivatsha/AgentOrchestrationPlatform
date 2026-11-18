/**
 * File: noRoleClaim.test.ts
 * Guards the rule "authorize nothing from a token role claim": scans every Console source file
 * (except this one) for the patterns that would read a role from a token, a session or a sign-in
 * request, so a reintroduced role-based UI decision fails the build.
 */
import { describe, expect, it } from 'vitest';

const sources = import.meta.glob('/src/**/*.{ts,tsx}', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;

/** Source patterns that mean "a role is read from the token, the session or the sign-in request". */
const FORBIDDEN: Array<[string, RegExp]> = [
  ['claims.role', /\bclaims\.role\b/],
  ['session.role / session?.role', /\bsession\??\.role\b/],
  ['Session[\'role\']', /Session\[['"]role['"]\]/],
  ['a role field on the dev token request', /DevTokenRequest[\s\S]{0,200}\brole\s*:/],
  ['AllowedRole', /\bAllowedRole\b/],
  ['roles={ on a guard', /<RouteGuard\s+roles=/],
  ['a role picker on sign-in', /id="role"|htmlFor="role"/],
];

describe('no code path reads a token role claim', () => {
  const files = Object.entries(sources).filter(([path]) => !path.endsWith('noRoleClaim.test.ts'));

  it('scans the real source tree', () => {
    expect(files.length).toBeGreaterThan(100);
  });

  it.each(FORBIDDEN)('finds no %s', (_label, pattern) => {
    const hits = files.filter(([, text]) => pattern.test(text)).map(([path]) => path);
    expect(hits).toEqual([]);
  });

  it('keeps `role` out of the decoded claims type', () => {
    const jwt = sources['/src/features/auth/jwt.ts'];
    const claims = jwt.slice(jwt.indexOf('interface DecodedClaims'), jwt.indexOf('}', jwt.indexOf('interface DecodedClaims')));
    expect(claims).not.toMatch(/\brole\b/);
  });
});
