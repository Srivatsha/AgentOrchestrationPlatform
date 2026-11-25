// File: boundary.test.ts
// The package boundary, enforced: no file under frontend/packages/flow-canvas/src may import from the
// host application (the `@/` alias, a path into `console/` or `frontend/console`, a design-token file,
// an API client) or mention the host's product name. A forbidden import fails the build.

import { readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

const SRC = dirname(fileURLToPath(import.meta.url));

/**
 * Lists every file under a folder, recursively.
 *
 * Steps:
 * 1. Read the folder; for each entry, recurse into folders and keep files.
 */
function listFiles(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const full = join(dir, name);
    return statSync(full).isDirectory() ? listFiles(full) : [full];
  });
}

/**
 * The module specifiers a source file imports or re-exports (static, side-effect, dynamic and require forms).
 *
 * Steps:
 * 1. Run one pattern per form over the source and collect each captured specifier.
 */
function importSpecifiers(source: string): string[] {
  const found: string[] = [];
  const patterns = [/\bfrom\s+['"]([^'"]+)['"]/g, /\bimport\s+['"]([^'"]+)['"]/g, /\bimport\(\s*['"]([^'"]+)['"]\s*\)/g, /\brequire\(\s*['"]([^'"]+)['"]\s*\)/g];
  for (const pattern of patterns) {
    for (const match of source.matchAll(pattern)) found.push(match[1]);
  }
  return found;
}

/**
 * Why an import specifier is not allowed, or null when it is fine.
 *
 * Steps:
 * 1. Refuse the host alias, any path into the console, any design-token file and anything that names an API or a client.
 */
function forbiddenReason(specifier: string): string | null {
  if (specifier.startsWith('@/')) return 'the host `@/` alias';
  if (specifier.includes('console/')) return 'a path into console/';
  if (specifier.includes('frontend/console')) return 'a path into frontend/console';
  if (specifier.includes('design-tokens')) return 'a design-token file';
  if (/(^|\/)api(\/|$)/i.test(specifier) || /client/i.test(specifier)) return 'an API client';
  return null;
}

describe('flow-canvas package boundary', () => {
  const files = listFiles(SRC).filter((f) => /\.(ts|tsx)$/.test(f) && !f.endsWith('boundary.test.ts'));

  it('scans the package sources', () => {
    expect(files.length).toBeGreaterThan(5);
  });

  it('imports nothing from the host application, design tokens or API clients', () => {
    const violations: string[] = [];
    for (const file of files) {
      for (const specifier of importSpecifiers(readFileSync(file, 'utf8'))) {
        const reason = forbiddenReason(specifier);
        if (reason) violations.push(`${file}: '${specifier}' is ${reason}`);
      }
    }
    expect(violations).toEqual([]);
  });

  it('names no host product anywhere', () => {
    const offenders = files.filter((file) => /swyft/i.test(readFileSync(file, 'utf8')));
    expect(offenders).toEqual([]);
  });

  it('imports only relative files, react and test tooling', () => {
    const odd: string[] = [];
    for (const file of files) {
      for (const specifier of importSpecifiers(readFileSync(file, 'utf8'))) {
        const ok =
          specifier.startsWith('./') ||
          specifier.startsWith('../') ||
          specifier === 'react' ||
          specifier === 'vitest' ||
          specifier.startsWith('@testing-library/');
        if (!ok) odd.push(`${file}: '${specifier}'`);
      }
    }
    expect(odd).toEqual([]);
  });

  it('the checker itself flags the forbidden forms', () => {
    expect(forbiddenReason('@/features/studio/x')).not.toBeNull();
    expect(forbiddenReason('../../console/src/a')).not.toBeNull();
    expect(forbiddenReason('../design-tokens/tokens.css')).not.toBeNull();
    expect(forbiddenReason('@/shared/api/httpClient')).not.toBeNull();
    expect(forbiddenReason('./routing')).toBeNull();
    expect(forbiddenReason('react')).toBeNull();
  });
});
