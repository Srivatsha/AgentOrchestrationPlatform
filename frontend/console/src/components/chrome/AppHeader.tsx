/**
 * File: AppHeader.tsx
 * The application header bar across the top of every authenticated page: product mark and name
 * (a link to the Dashboard), the current tenant, an optional slot for the project selector, the
 * environment badge, a Help link and the user menu. `AppHeaderView` is purely presentational (props
 * in, markup out) so the style guide and tests can render it without a session; `AppHeader` is the
 * container that feeds it the tenant, user and environment from the auth context and build config.
 */
import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { useAuth } from '../../auth/AuthContext';
import { useTenantId } from '../../auth/TenantContext';
import { ProjectDropdown } from '../ProjectDropdown';
import { readAppInfo, type AppInfo } from './appInfo';
import { UserMenu } from './UserMenu';

/** Props of the presentational header. */
export interface AppHeaderViewProps {
  /** Environment and product info (see `readAppInfo`). */
  info: AppInfo;
  /** Tenant label to show, or null to hide the tenant badge. */
  tenant: string | null;
  /** Full tenant id for the badge tooltip. */
  tenantId?: string;
  /** Signed-in user label, or null when there is no session (hides the user menu). */
  user: string | null;
  /** Full user id for the tooltip. */
  userId?: string;
  /** Called by the menu's Sign out. */
  onSignOut(): void;
  /** True to show a "Permissions unavailable" alert next to the user menu. */
  permissionsFailed?: boolean;
  /** Optional slot between tenant and environment, used for the project selector. */
  projectSlot?: ReactNode;
}

/**
 * Renders the header from props alone.
 * @param props See {@link AppHeaderViewProps}.
 */
export function AppHeaderView({ info, tenant, tenantId, user, userId, onSignOut, permissionsFailed, projectSlot }: AppHeaderViewProps) {
  return (
    <header className="flex h-header flex-none items-center gap-3 border-b border-line bg-surface px-4">
      <Link to="/dashboard" className="flex items-center gap-2 rounded-md pr-1" aria-label={`${info.productName} home`}>
        <span
          className="flex h-7 w-7 flex-none items-center justify-center rounded-md bg-accent font-display text-sm font-bold text-accent-ink"
          aria-hidden="true"
        >
          A
        </span>
        <span className="hidden truncate font-display text-sm font-semibold text-ink sm:inline">{info.productName}</span>
      </Link>

      {tenant && (
        <span
          className="inline-flex min-w-0 items-center gap-1.5 rounded-full border border-line bg-surface-2 px-2.5 py-1 text-xs text-ink-soft"
          title={tenantId ? `Current tenant (${tenantId})` : 'Current tenant'}
        >
          <span className="h-1.5 w-1.5 flex-none rounded-full bg-success" aria-hidden="true" />
          <span className="truncate">{tenant}</span>
        </span>
      )}

      <div className="ml-auto flex items-center gap-3">
        {projectSlot}
        <span
          className={`rounded-sm px-2 py-0.5 text-xs font-semibold uppercase tracking-wide ${
            info.isProduction ? 'bg-warning-tint text-warning' : 'bg-accent-tint text-accent'
          }`}
          title="Environment"
        >
          {info.environment}
        </span>
        {info.docsUrl ? (
          <a href={info.docsUrl} target="_blank" rel="noreferrer" className="btn-ghost btn-sm">
            Help
          </a>
        ) : (
          <span className="px-2 text-xs text-ink-muted" title="No documentation link is configured for this build">
            Help
          </span>
        )}
        {permissionsFailed && (
          <span className="hidden text-xs text-danger md:inline" role="alert" title="GET /api/v1/session/me failed, so actions are hidden. Reload or sign in again.">
            Permissions unavailable
          </span>
        )}
        {user && <UserMenu name={user} fullId={userId} onSignOut={onSignOut} />}
      </div>
    </header>
  );
}

/**
 * The container: reads the session, tenant, names and permission state and renders the view.
 * Falls back to the raw ids while the `session/me` names are unresolved, never a blank chrome.
 */
export function AppHeader() {
  const { session, permissions, names, signOut } = useAuth();
  const tenantId = useTenantId();
  return (
    <AppHeaderView
      info={readAppInfo()}
      tenant={tenantId ? (names.tenantName ?? tenantId) : null}
      tenantId={tenantId ?? undefined}
      user={session ? (names.userDisplayName ?? session.userId) : null}
      userId={session?.userId}
      onSignOut={signOut}
      permissionsFailed={permissions.status === 'failed'}
      projectSlot={<ProjectDropdown />}
    />
  );
}
