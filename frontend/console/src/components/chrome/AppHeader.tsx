/**
 * File: AppHeader.tsx
 * The application header bar across the top of every authenticated page: product mark and name
 * (a link to the Dashboard), the environment badge, the tenant menu and the user menu (which holds Help, Theme and Sign out). `AppHeaderView` is purely presentational (props
 * in, markup out) so the style guide and tests can render it without a session; `AppHeader` is the
 * container that feeds it the tenant, user and environment from the auth context and build config.
 * Updated 2026-11-11 (build-console-brand): the bar is the red Swyft band with a 3px gold rule; the brand is the chip mark, a divider and the name (plus the tagline on wide screens); all on header tokens, identical in light and dark.
 * Updated 2026-11-11 (build-console-brand): the bar is the red Swyft band with a 3px gold rule; the brand is the chip mark, a divider and the name (plus the tagline on wide screens); all on header tokens, identical in light and dark.
 * Updated 2026-11-11 (build-tenant-switcher): the project selector left the header (pages render it), and the tenant menu sits on the right after the environment badge. The tenant badge is a menu of the caller's memberships (`TenantMenu`); the
 * container switches only through the `useAuth().switchTenant` seam, then clears per-tenant client state and returns to the Dashboard.
 * Updated 2026-11-08 (build-user-docs): Help is always a link (the in-app guide, or the VITE_DOCS_URL override).
 * Updated 2026-11-11 (owner direction): Help moved from the header bar into the user menu.
 */
import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useAuth } from '../../auth/AuthContext';
import { useTenantId } from '../../auth/TenantContext';
import { getTenantMemberships } from '../../api/sessionClient';
import type { TenantMembership } from '../../api/types';
import { useSelectedProject } from '../../projects/ProjectContext';
import { BrandLockup } from './BrandLockup';
import { readAppInfo, type AppInfo } from './appInfo';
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
}

/**
 * Renders the header from props alone.
 * @param props See {@link AppHeaderViewProps}.
 */
export function AppHeaderView({ info, tenant, tenantId, user, userId, onSignOut, permissionsFailed, memberships = [], onSwitchTenant = () => {}, switchingTenant, switchError }: AppHeaderViewProps) {
  return (
    <header className="flex print:hidden h-header flex-none items-center gap-3 border-b-[3px] border-header-rule bg-header-bg px-4 text-header-ink">
      <Link to="/dashboard" className="header-control flex items-center px-1.5 py-1" aria-label={`${info.productName} home`}>
        <BrandLockup info={info} />
      </Link>

      <div className="ml-auto flex items-center gap-3">
        <span
          className={`rounded-sm px-2 py-0.5 text-xs font-semibold uppercase tracking-wide ${
            info.isProduction ? 'bg-header-badge-prod-bg text-header-badge-prod-ink' : 'bg-header-badge-bg text-header-badge-ink'
          }`}
          title="Environment"
        >
          {info.environment}
        </span>
        {tenant && (
          <TenantMenu label={tenant} tenantId={tenantId} memberships={memberships} onSwitch={onSwitchTenant} switching={switchingTenant} />
        )}
        {switchError && (
          <span className="rounded-sm bg-header-badge-prod-bg px-1.5 py-0.5 text-xs text-header-badge-prod-ink" role="alert">
            {switchError}
          </span>
        )}
        {permissionsFailed && (
          <span className="hidden rounded-sm bg-header-badge-prod-bg px-1.5 py-0.5 text-xs text-header-badge-prod-ink md:inline" role="alert" title="GET /api/v1/session/me failed, so actions are hidden. Reload or sign in again.">
            Permissions unavailable
          </span>
        )}
        {user && <UserMenu name={user} fullId={userId} onSignOut={onSignOut} docs={info} />}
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
    />
  );
}
