/**
 * File: AppHeader.tsx
 * The application header bar across the top of every authenticated page: product mark and name
 * (a link to the Dashboard), the current tenant, an optional slot for the project selector, the
 * environment badge, a Help link and the user menu. `AppHeaderView` is purely presentational (props
 * in, markup out) so the style guide and tests can render it without a session; `AppHeader` is the
 * container that feeds it the tenant, user and environment from the auth context and build config.
 * Updated 2026-11-11 (build-tenant-switcher): the tenant badge is a menu of the caller's memberships (`TenantMenu`); the
 * container switches only through the `useAuth().switchTenant` seam, then clears per-tenant client state and returns to the Dashboard.
 * Updated 2026-11-08 (build-user-docs): Help is always a link (the in-app guide, or the VITE_DOCS_URL override).
 */
import { useCallback, useEffect, useState, type ReactNode } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useAuth } from '../../auth/AuthContext';
import { useTenantId } from '../../auth/TenantContext';
import { getTenantMemberships } from '../../api/sessionClient';
import type { TenantMembership } from '../../api/types';
import { useSelectedProject } from '../../projects/ProjectContext';
import { ProjectDropdown } from '../ProjectDropdown';
import { readAppInfo, type AppInfo } from './appInfo';
import { DocsLink } from './DocsLink';
import { TenantMenu } from './TenantMenu';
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
  /** The caller's tenant memberships; fewer than two shows the plain badge. */
  memberships?: readonly TenantMembership[];
  /** Called with the tenant id chosen in the tenant menu. */
  onSwitchTenant?(tenantId: string): void;
  /** True while a tenant switch is in flight. */
  switchingTenant?: boolean;
  /** A short message when the last switch failed, or null. */
  switchError?: string | null;
  /** Optional slot between tenant and environment, used for the project selector. */
  projectSlot?: ReactNode;
}

/**
 * Renders the header from props alone.
 * @param props See {@link AppHeaderViewProps}.
 */
export function AppHeaderView({ info, tenant, tenantId, user, userId, onSignOut, permissionsFailed, projectSlot, memberships = [], onSwitchTenant = () => {}, switchingTenant, switchError }: AppHeaderViewProps) {
  return (
    <header className="flex print:hidden h-header flex-none items-center gap-3 border-b border-line bg-surface px-4">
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
        <TenantMenu label={tenant} tenantId={tenantId} memberships={memberships} onSwitch={onSwitchTenant} switching={switchingTenant} />
      )}
      {switchError && (
        <span className="text-xs text-danger" role="alert">
          {switchError}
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
        <DocsLink info={info} className="btn-ghost btn-sm">
          Help
        </DocsLink>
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
  const { session, permissions, names, signOut, switchTenant } = useAuth();
  const tenantId = useTenantId();
  const navigate = useNavigate();
  const { setSelectedProjectId } = useSelectedProject();
  const [memberships, setMemberships] = useState<TenantMembership[]>([]);
  const [switching, setSwitching] = useState(false);
  const [switchError, setSwitchError] = useState<string | null>(null);

  // The memberships belong to the signed-in user and are re-read whenever the acting tenant changes.
  useEffect(() => {
    if (!tenantId) {
      setMemberships([]);
      return;
    }
    let cancelled = false;
    getTenantMemberships()
      .then((list) => {
        if (!cancelled) setMemberships(list);
      })
      .catch(() => {
        // No list means no menu: the plain badge stays and the server remains the authority.
        if (!cancelled) setMemberships([]);
      });
    return () => {
      cancelled = true;
    };
  }, [tenantId]);

  /**
   * Switches tenant through the auth seam and resets everything that was per-tenant.
   * @param targetTenantId The tenant chosen in the menu.
   * @remarks
   * Steps:
   * 1. Call `switchTenant` (the seam); on refusal show a short message and keep the current tenant.
   * 2. Clear the selected project (state and its stored copy), which belongs to the old tenant.
   * 3. Navigate to the Dashboard; the shell re-keys its page outlet on the tenant id, so every page
   *    remounts and refetches under the new token (an in-app reset, not a browser reload, so the
   *    in-memory session survives).
   */
  const handleSwitch = useCallback(
    async (targetTenantId: string) => {
      setSwitchError(null);
      setSwitching(true);
      try {
        await switchTenant(targetTenantId);
        setSelectedProjectId(null);
        navigate('/dashboard');
      } catch {
        setSwitchError('Could not switch tenant.');
      } finally {
        setSwitching(false);
      }
    },
    [switchTenant, setSelectedProjectId, navigate],
  );

  return (
    <AppHeaderView
      info={readAppInfo()}
      tenant={tenantId ? (names.tenantName ?? tenantId) : null}
      tenantId={tenantId ?? undefined}
      user={session ? (names.userDisplayName ?? session.userId) : null}
      userId={session?.userId}
      onSignOut={signOut}
      permissionsFailed={permissions.status === 'failed'}
      memberships={memberships}
      onSwitchTenant={(id) => void handleSwitch(id)}
      switchingTenant={switching}
      switchError={switchError}
      projectSlot={<ProjectDropdown />}
    />
  );
}
