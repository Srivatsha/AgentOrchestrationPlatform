/**
 * File: DocsLink.tsx
 * Added 2026-11-08 (build-user-docs). The one link the header (Help) and footer (Docs) share, so both
 * always agree on where documentation lives: the in-app guide at `/help` by default, or the external
 * `VITE_DOCS_URL` override when a build sets one (see `appInfo.ts`).
 */
import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import type { AppInfo } from './appInfo';

/**
 * Renders the documentation link.
 * @param info Build info carrying `docsUrl` and `docsIsExternal`.
 * @param className Styling classes from the caller (header and footer style it differently).
 * @param children The visible text ("Help" or "Docs").
 * @remarks
 * Steps:
 * 1. External override: a plain anchor that opens in a new tab with `noreferrer`.
 * 2. Otherwise: a router `Link` to the in-app guide, so navigation keeps the session and shell.
 */
export function DocsLink({ info, className, children }: { info: Pick<AppInfo, 'docsUrl' | 'docsIsExternal'>; className?: string; children: ReactNode }) {
  if (info.docsIsExternal) {
    return (
      <a href={info.docsUrl} target="_blank" rel="noreferrer" className={className}>
        {children}
      </a>
    );
  }
  return (
    <Link to={info.docsUrl} className={className}>
      {children}
    </Link>
  );
}
