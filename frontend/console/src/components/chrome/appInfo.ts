/**
 * File: appInfo.ts
 * Where the application chrome (header badge, footer) gets its environment name, version, build and
 * documentation link: build-time `VITE_*` variables, never literals in a component. Each has a
 * neutral fallback so an unconfigured build still renders honestly (the Vite mode as environment,
 * "unversioned" as version, no docs link) instead of claiming something it does not know.
 *
 * Updated 2026-11-08 (build-console-design-system review): pick has a doc comment.
 */

/** What the chrome shows about this running build. */
export interface AppInfo {
  /** Product name; the one place it is written for the header and footer. */
  readonly productName: string;
  /** Environment label, e.g. "Dev" (from `VITE_ENVIRONMENT_NAME`, else the capitalised Vite mode). */
  readonly environment: string;
  /** True when the environment name looks like production, so the badge can warn. */
  readonly isProduction: boolean;
  /** Version string (from `VITE_APP_VERSION`, else "unversioned"). */
  readonly version: string;
  /** Build identifier (from `VITE_APP_BUILD`), or null when none was injected. */
  readonly build: string | null;
  /** Documentation URL (from `VITE_DOCS_URL`), or null when not configured. */
  readonly docsUrl: string | null;
}

/** The subset of `import.meta.env` this reads, so tests can pass a plain object. */
export interface AppInfoEnv {
  readonly MODE?: string;
  readonly VITE_ENVIRONMENT_NAME?: string;
  readonly VITE_APP_VERSION?: string;
  readonly VITE_APP_BUILD?: string;
  readonly VITE_DOCS_URL?: string;
}

/**
 * Reads the chrome's app info from build-time environment.
 * @param env The environment record; defaults to `import.meta.env`.
 * @returns The resolved {@link AppInfo}.
 * @remarks
 * Steps:
 * 1. Trim each variable; treat empty as unset.
 * 2. Environment: configured name, else the capitalised Vite mode, else "Local".
 * 3. Version falls back to "unversioned"; build and docs URL fall back to null.
 */
export function readAppInfo(env: AppInfoEnv = import.meta.env): AppInfo {
  /** Trims a build variable; returns null when it is missing or blank. */
  const pick = (v: string | undefined) => (v && v.trim() !== '' ? v.trim() : null);
  const mode = pick(env.MODE);
  const environment = pick(env.VITE_ENVIRONMENT_NAME) ?? (mode ? mode.charAt(0).toUpperCase() + mode.slice(1) : 'Local');
  return {
    productName: 'Agent Orchestration',
    environment,
    isProduction: /^prod/i.test(environment),
    version: pick(env.VITE_APP_VERSION) ?? 'unversioned',
    build: pick(env.VITE_APP_BUILD),
    docsUrl: pick(env.VITE_DOCS_URL),
  };
}
