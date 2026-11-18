/**
 * File: DocsLink.tsx
 * Added 2026-11-08 (build-user-docs). The one link the header (Help) and footer (Docs) share, so both
 * always agree on where documentation lives: the in-app guide at `/help` by default, or the external
 * `VITE_DOCS_URL` override when a build sets one (see `appInfo.ts`).
 * Updated 2026-11-11: Help moved from the header bar into the user menu, so the link accepts a `role` and `onClick`
 * (the menu renders it as a `menuitem` and closes itself when it is chosen).
 */
import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import type { AppInfo } from './appInfo';

/**
 * Renders the documentation link.
 * @param info Build info carrying `docsUrl` and `docsIsExternal`.
 * @param className Styling classes from the caller (header and footer style it differently).
 * @param children The visible text ("Help" or "Docs").
 * @param role Optional ARIA role, such as `menuitem` inside the user menu.
 * @param onClick Optional click handler, such as closing the menu.
 * @remarks
 * Steps:
 * 1. External override: a plain anchor that opens in a new tab with `noreferrer`.
 * 2. Otherwise: a router `Link` to the in-app guide, so navigation keeps the session and shell.
 */
export function DocsLink({
  info,
  className,
  children,
  role,
  onClick,
}: {
  info: Pick<AppInfo, 'docsUrl' | 'docsIsExternal'>;
  className?: string;
  children: ReactNode;
  role?: string;
  onClick?(): void;
}) {
  if (info.docsIsExternal) {
    return (
      <a href={info.docsUrl} target="_blank" rel="noreferrer" className={className} role={role} onClick={onClick}>
        {children}
      </a>
    );
  }
  return (
    <Link to={info.docsUrl} className={className} role={role} onClick={onClick}>
      {children}
    </Link>
  );
}
