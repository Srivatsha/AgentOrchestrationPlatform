/**
 * File: AppShell.tsx
 * The authenticated app's chrome: an application header across the top (`chrome/AppHeader`), a
 * collapsible, grouped left nav, the page content, and an application footer (`chrome/AppFooter`)
 * across the bottom. The footer is a sibling of `<main>`, so Workflow Studio's full-height canvas
 * (which fills `<main>`) ends above it. Kept as one shell component (rather than scattering nav links across every page) so
 * the product reads as one consistent console no matter which route is active, and so keyboard
 * focus order is predictable (skip link -> nav -> page content) on every page.
 *
 * The collapse state is a per-viewer convenience persisted to `localStorage` only -- never state
 * that needs to be shared or read back by anything else, per this app's own browser-storage
 * discipline (tokens stay in-memory; this is purely "which way did I leave the sidebar").
 *
 * Updated 2026-11-11 (build-tenant-switcher): the page outlet is keyed by tenant id, so a tenant switch remounts the page.
 * Updated 2026-11-11 (owner decision after build-project-scoping): nav links to project-scoped pages carry the current
 * project, so moving between pages from the menu keeps the scope instead of resetting to "All projects".
 * Updated 2026-11-08 (build-user-docs): the header, nav and footer carry `print:hidden` and the scroll
 * containers become `print:overflow-visible`, so a guide page prints as its content alone.
 * Updated 2026-11-18 (owner: make the rotation badge stand out): Admins see an amber dot (red when a key refresh was
 * refused) on Configure > Models whenever secret health needs attention, from the same useSecretHealth read as the badge,
 * so it is noticed from any page, including with the sidebar collapsed.
 * Updated 2026-11-29 (approval counts, owner): the shell mounts `ApprovalCountsProvider` (one shared read, 30 s refresh) and the Approvals nav item carries one badge with the total waiting for the user (Inbox plus Project links), with the accessible name "Approvals, 3 waiting"; hidden at zero.
 * Updated 2026-11-25 (build-canvas-connectors, pass C): while the shared focus flag (`useFocusMode`, set by Workflow Studio) is on, the application header and left nav are not rendered.
 */
import { useState, type ReactNode } from 'react';
import { NavLink, Outlet, useLocation } from 'react-router-dom';
import { useAuth } from '@/features/auth/AuthContext';
import { useTenantId } from '@/features/auth/TenantContext';
import { AppHeader } from './chrome/AppHeader';
import { AppFooter } from './chrome/AppFooter';
import { NAV_GROUPS } from './navConfig';
import { PROJECT_SCOPE_PARAM } from '@/features/projects/useProjectScope';
import { visibleNavGroups } from './navVisibility';
import { IconChevronsLeft } from '@/shared/ui/icons';
import { useSecretHealth } from '@/features/admin/secretHealth/useSecretHealth';
import { useFocusMode } from '@/shared/hooks/useFocusMode';
import { ApprovalCountsProvider, useApprovalCounts } from '@/features/approvals/counts/ApprovalCountsProvider';

const SIDEBAR_COLLAPSED_KEY = 'console.sidebarCollapsed';

/**
 * Reads whether the sidebar should start collapsed.
 * @returns `true` when the viewer left it collapsed, or, with no stored choice, when the viewport is narrow (under 768px).
 * @remarks
 * Steps:
 * 1. Read `SIDEBAR_COLLAPSED_KEY` from `localStorage`; an explicit `'1'` or `'0'` wins.
 * 2. With no stored choice, collapse on a narrow viewport (`matchMedia`, absent in some test environments).
 * 3. If storage throws (private mode / blocked), fall back to the narrow-viewport rule rather than failing the shell.
 */
function readPersistedCollapsed(): boolean {
  let stored: string | null = null;
  try {
    stored = localStorage.getItem(SIDEBAR_COLLAPSED_KEY);
  } catch {
    stored = null;
  }
  if (stored === '1') return true;
  if (stored === '0') return false;
  return typeof window.matchMedia === 'function' && window.matchMedia('(max-width: 767px)').matches;
}

/**
 * Works out the project scope the current page is showing, for the nav links to carry.
 * @param pathname The current path.
 * @param search The current query string.
 * @returns The project id, or null for "All projects".
 * @remarks
 * Steps:
 * 1. Use `?projectId=` when the page has it (Dashboard, Studio, Environments, Runs, Queues, Assets).
 * 2. Otherwise use the project in a `/projects/:projectId` path.
 * 3. `/projects/shared` is the tenant-wide "Shared" entry, not a project, so it carries no scope.
 * 4. Otherwise there is no scope.
 */
export function currentProjectScope(pathname: string, search: string): string | null {
  const fromQuery = new URLSearchParams(search).get(PROJECT_SCOPE_PARAM);
  if (fromQuery) return fromQuery;
  const match = /^\/projects\/([^/?#]+)/.exec(pathname);
  if (!match) return null;
  const id = decodeURIComponent(match[1]);
  return id === 'shared' ? null : id;
}

/**
 * Builds a nav link's target, carrying the project scope to pages that read it.
 * @param to The link's route.
 * @param scoped Whether that page reads the project scope.
 * @param projectId The current scope, or null.
 * @returns The route, with the scope added when it applies.
 * @remarks
 * Steps:
 * 1. Unscoped pages, or no current scope: the plain route.
 * 2. Projects: the project's own page, `/projects/:projectId`.
 * 3. Other scoped pages: the route plus `?projectId=`.
 */
export function scopedNavTarget(to: string, scoped: boolean | undefined, projectId: string | null): string {
  if (!scoped || !projectId) return to;
  if (to === '/projects') return `/projects/${encodeURIComponent(projectId)}`;
  return `${to}?${PROJECT_SCOPE_PARAM}=${encodeURIComponent(projectId)}`;
}

/** Something on a nav target needs the viewer's attention: the dot's tone and its screen-reader text. */
interface NavAttention {
  readonly tone: 'warning' | 'danger';
  readonly label: string;
}

/** A number waiting on a nav target: the badge's count and the accessible name that replaces the plain label ("Approvals, 3 waiting"). */
interface NavBadge {
  readonly count: number;
  readonly label: string;
}

/** One left-nav link, active-state-aware, with an icon, (when expanded) a label, an optional attention dot and an optional count badge. */
function NavItem({ to, label, icon, collapsed, attention, badge }: { to: string; label: string; icon: ReactNode; collapsed: boolean; attention?: NavAttention; badge?: NavBadge }) {
  return (
    <NavLink
      to={to}
      title={collapsed ? label : undefined}
      aria-label={badge ? badge.label : undefined}
      className={({ isActive }) =>
        `group flex items-center gap-2.5 rounded-sm px-2.5 py-2 text-nav-item font-medium transition-colors ${
          isActive
            ? 'bg-accent-wash font-semibold text-accent-text shadow-[inset_3px_0_0_0_var(--color-accent)]'
            : 'text-ink hover:bg-surface-2'
        }`
      }
    >
      {({ isActive }) => (
        <>
      {/* The icon inherits the link's colour on active; otherwise muted grey, darker on hover (same in both themes). */}
      <span aria-hidden="true" className={`relative flex-none ${isActive ? 'text-accent-text' : 'text-ink-muted group-hover:text-ink'}`}>
        {icon}
        {attention && collapsed && (
          <span aria-hidden="true" className={`absolute -right-1 -top-1 h-2.5 w-2.5 rounded-full ring-2 ring-surface ${attention.tone === 'danger' ? 'bg-danger' : 'bg-warning'}`} />
        )}
        {badge && collapsed && (
          <span aria-hidden="true" data-testid="nav-badge" className="absolute -right-2 -top-2 min-w-4 rounded-full bg-accent px-1 text-center text-[10px] font-semibold leading-4 text-accent-ink ring-2 ring-surface">
            {badge.count > 99 ? '99+' : badge.count}
          </span>
        )}
      </span>
      {!collapsed && <span className="truncate">{label}</span>}
      {badge && !collapsed && (
        <span aria-hidden="true" data-testid="nav-badge" className="ml-auto min-w-5 flex-none rounded-full bg-accent px-1.5 text-center text-xs font-semibold leading-5 text-accent-ink">
          {badge.count > 99 ? '99+' : badge.count}
        </span>
      )}
      {attention && !collapsed && (
        <span aria-hidden="true" className={`ml-auto h-2.5 w-2.5 flex-none rounded-full ${attention.tone === 'danger' ? 'bg-danger' : 'bg-warning'}`} />
      )}
      {attention && <span className="sr-only">{` (${attention.label})`}</span>}
        </>
      )}
    </NavLink>
  );
}

/**
 * A labeled group of nav items: a small uppercase bold heading (hidden when collapsed) and a thin divider above every group but the first.
 * Updated 2026-11-20 (build-console-polish redesign): identical structure, spacing and sizes in light and dark; only token colours differ.
 */
function NavGroup({ label, collapsed, children }: { label: string; collapsed: boolean; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-0.5 border-t border-line pt-3 first:border-t-0 first:pt-0" data-nav-group={label}>
      {!collapsed && (
        <div className="px-2.5 pb-1 text-nav-heading font-bold uppercase tracking-[0.1em] text-ink-muted">
          {label}
        </div>
      )}
      {children}
    </div>
  );
}

/** Renders the authenticated shell around whatever route is active (`<Outlet />`), with the shared approval counts available to the nav and the pages. */
export function AppShell() {
  return (
    <ApprovalCountsProvider>
      <AppShellFrame />
    </ApprovalCountsProvider>
  );
}

/** The shell's header, nav, page outlet and footer (inside the approval counts provider). */
function AppShellFrame() {
  const approvalCounts = useApprovalCounts().counts;
  const waiting = approvalCounts?.total ?? 0;
  const approvalsBadge: NavBadge | undefined = waiting > 0 ? { count: waiting, label: `Approvals, ${waiting} waiting` } : undefined;
  const { permissions } = useAuth();
  const location = useLocation();
  const scope = currentProjectScope(location.pathname, location.search);
  const tenantId = useTenantId();
  const focus = useFocusMode(); // Workflow Studio focus mode: skip the application header and left nav.
  const [collapsed, setCollapsed] = useState(readPersistedCollapsed);
  // Admin-only: secret health that needs attention marks Configure > Models (empty for everyone else).
  const secretHealth = useSecretHealth();
  const modelsAttention: NavAttention | undefined = secretHealth.affected.length === 0
    ? undefined
    : secretHealth.refused
      ? { tone: 'danger', label: 'key refresh refused' }
      : { tone: 'warning', label: 'key rotation needed' };

  /**
   * Flips the sidebar between collapsed and expanded and remembers the choice.
   * @remarks
   * Steps:
   * 1. Compute the opposite of the current state inside the state updater.
   * 2. Persist it to `localStorage` as `'1'` / `'0'`; a storage failure is ignored (preference is best-effort).
   * 3. Return the new state so the layout re-renders.
   */
  function toggleCollapsed() {
    setCollapsed((prev) => {
      const next = !prev;
      try {
        localStorage.setItem(SIDEBAR_COLLAPSED_KEY, next ? '1' : '0');
      } catch {
        // Best-effort only -- a private/blocked-storage browser just loses the preference across reloads.
      }
      return next;
    });
  }

  return (
    // Fixed to the real viewport height (h-screen + overflow-hidden), not min-h-screen - per a
    // real bug found 2026-11-01 (Workflow Studio's chat panel: a long AI reply grew the whole
    // page instead of scrolling inside its own pane, pushing the left/center panes out of view).
    // Root cause: min-h-screen lets this shell grow taller than the viewport with its content, so
    // <main>'s own flex-1 overflow-y-auto never actually had a bounded height to clip against -
    // every descendant's internal scroll areas were silently defeated the same way, on every
    // page, not just Studio. With a fixed h-screen root (plus min-h-0 on both nested flex rows
    // below, the standard fix for Flexbox's own default min-height:auto on a flex item, which
    // otherwise refuses to shrink a flex-grow child below its content's size), <main> becomes the
    // one real scrolling region for every page: the left nav and top header now stay pinned while
    // only page content scrolls, instead of the whole document (nav included) scrolling away.
    <div className="h-screen overflow-hidden flex flex-col bg-bg print:h-auto print:overflow-visible">
      <a
        href="#main-content"
        className="sr-only focus:not-sr-only focus:absolute focus:z-50 focus:m-2 focus:rounded-sm focus:bg-accent focus:px-3 focus:py-2 focus:text-accent-ink"
      >
        Skip to main content
      </a>

      {!focus && <AppHeader />}

      <div className="flex flex-1 min-h-0 print:block">
        {!focus && (
        <aside
          className={`flex flex-none flex-col print:hidden border-r border-line bg-surface transition-[width] duration-150 ${
            collapsed ? 'w-16' : 'w-60'
          }`}
        >
          <nav aria-label="Primary" className="flex flex-1 min-h-0 flex-col gap-3 overflow-y-auto px-2.5 py-4">
            {/* The groups come from navConfig.tsx: one definition, so a new group is a data change. */}
            {visibleNavGroups(NAV_GROUPS, permissions.status === 'ready' ? permissions.codes : undefined).map((group) => (
              <NavGroup key={group.key} label={group.label} collapsed={collapsed}>
                {group.items.map((item) => (
                  <NavItem key={item.to} to={scopedNavTarget(item.to, item.scoped, scope)} label={item.label} icon={item.icon(18)} collapsed={collapsed} attention={item.to === '/models' ? modelsAttention : undefined} badge={item.to === '/approvals' ? approvalsBadge : undefined} />
                ))}
              </NavGroup>
            ))}
          </nav>

          <button
            type="button"
            onClick={toggleCollapsed}
            aria-label={collapsed ? 'Expand sidebar' : 'Collapse sidebar'}
            className="flex items-center gap-2 border-t border-line px-4 py-3 text-xs font-medium text-ink-muted hover:bg-surface-2 hover:text-ink-soft"
          >
            <IconChevronsLeft size={16} className={collapsed ? 'rotate-180' : ''} />
            {!collapsed && <span>Collapse</span>}
          </button>
        </aside>
        )}

        <div className="flex flex-1 min-h-0 min-w-0 flex-col print:block">
          <main id="main-content" className="relative flex-1 min-h-0 overflow-y-auto p-6 print:overflow-visible print:p-0">
            {/* Keyed by tenant: switching tenant remounts the page, dropping every per-tenant fetch and local state. */}
            <Outlet key={tenantId ?? 'none'} />
          </main>
        </div>
      </div>

      <AppFooter />
    </div>
  );
}
