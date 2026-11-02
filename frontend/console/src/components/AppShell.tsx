/**
 * File: AppShell.tsx
 * The authenticated app's chrome: a collapsible, grouped left nav plus a top bar (tenant/session/
 * sign-out). Kept as one shell component (rather than scattering nav links across every page) so
 * the product reads as one consistent console no matter which route is active, and so keyboard
 * focus order is predictable (skip link -> nav -> page content) on every page.
 *
 * The collapse state is a per-viewer convenience persisted to `localStorage` only -- never state
 * that needs to be shared or read back by anything else, per this app's own browser-storage
 * discipline (tokens stay in-memory; this is purely "which way did I leave the sidebar").
 */
import { useEffect, useState, type ReactNode } from 'react';
import { NavLink, Outlet } from 'react-router-dom';
import { getSessionProfile } from '../api/sessionClient';
import { useAuth } from '../auth/AuthContext';
import { useTenantId } from '../auth/TenantContext';
import { ProjectDropdown } from './ProjectDropdown';
import {
  IconApprovals,
  IconChevronsLeft,
  IconDashboard,
  IconPersonas,
  IconProjects,
  IconSignOut,
  IconStudio,
} from './icons';

const SIDEBAR_COLLAPSED_KEY = 'console.sidebarCollapsed';

function readPersistedCollapsed(): boolean {
  try {
    return localStorage.getItem(SIDEBAR_COLLAPSED_KEY) === '1';
  } catch {
    return false;
  }
}

/** One left-nav link, active-state-aware, with an icon and (when expanded) a label. */
function NavItem({ to, label, icon, collapsed }: { to: string; label: string; icon: ReactNode; collapsed: boolean }) {
  return (
    <NavLink
      to={to}
      title={collapsed ? label : undefined}
      className={({ isActive }) =>
        `group flex items-center gap-3 rounded-md px-3 py-2 text-sm font-medium transition-colors ${
          isActive
            ? 'bg-accent-tint text-accent'
            : 'text-ink-soft hover:bg-surface-2 hover:text-ink'
        }`
      }
    >
      <span className="flex-none">{icon}</span>
      {!collapsed && <span className="truncate">{label}</span>}
    </NavLink>
  );
}

/** A labeled group of nav items, with a small-caps section header (hidden when collapsed). */
function NavGroup({ label, collapsed, children }: { label: string; collapsed: boolean; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-1">
      {!collapsed && (
        <div className="px-3 pb-1 pt-3 text-[11px] font-semibold uppercase tracking-wider text-ink-muted">
          {label}
        </div>
      )}
      {children}
    </div>
  );
}

/** Renders the authenticated shell around whatever route is active (`<Outlet />`). */
export function AppShell() {
  const { session, signOut } = useAuth();
  const tenantId = useTenantId();
  const [collapsed, setCollapsed] = useState(readPersistedCollapsed);
  // Human-readable names for the GUIDs this shell's chrome displays (sidebar user label, header
  // tenant badge) -- see sessionClient.ts's own header for the real UX bug this fixes. Fetched
  // once per signed-in user (keyed on session.userId below), never on every render: a plain
  // `null` means "not resolved yet or the lookup failed," in which case the raw id is still shown
  // rather than a blank/broken chrome (GET /api/v1/session/me's own doc comment on why either
  // name may legitimately come back null).
  const [tenantName, setTenantName] = useState<string | null>(null);
  const [userDisplayName, setUserDisplayName] = useState<string | null>(null);

  useEffect(() => {
    if (!session) {
      setTenantName(null);
      setUserDisplayName(null);
      return;
    }

    let cancelled = false;
    getSessionProfile()
      .then((profile) => {
        if (!cancelled) {
          setTenantName(profile.tenantName);
          setUserDisplayName(profile.userDisplayName);
        }
      })
      .catch(() => {
        // Honest fallback, not a crash -- the raw id each caller already renders below stays
        // exactly as it was before this lookup existed.
        if (!cancelled) {
          setTenantName(null);
          setUserDisplayName(null);
        }
      });

    return () => {
      cancelled = true;
    };
  }, [session?.userId]);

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

  const initial = session?.userId?.trim().charAt(0).toUpperCase() || '?';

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
    <div className="h-screen overflow-hidden flex flex-col bg-bg">
      <a
        href="#main-content"
        className="sr-only focus:not-sr-only focus:absolute focus:z-50 focus:m-2 focus:rounded-sm focus:bg-accent focus:px-3 focus:py-2 focus:text-accent-ink"
      >
        Skip to main content
      </a>

      <div className="flex flex-1 min-h-0">
        <aside
          className={`flex flex-none flex-col border-r border-line bg-surface transition-[width] duration-150 ${
            collapsed ? 'w-16' : 'w-60'
          }`}
        >
          <div className={`flex items-center gap-2 border-b border-line px-4 py-4 ${collapsed ? 'justify-center px-2' : ''}`}>
            <span className="flex h-7 w-7 flex-none items-center justify-center rounded-md bg-accent font-display text-sm font-bold text-accent-ink">
              A
            </span>
            {!collapsed && (
              <span className="truncate font-display text-sm font-semibold text-ink">Agent Orchestration</span>
            )}
          </div>

          <nav aria-label="Primary" className="flex flex-1 min-h-0 flex-col gap-1 overflow-y-auto px-2 py-2">
            <NavGroup label="Overview" collapsed={collapsed}>
              <NavItem to="/dashboard" label="Dashboard" icon={<IconDashboard size={18} />} collapsed={collapsed} />
            </NavGroup>

            {/*
              Regrouped 2026-10-30 (flat project scoping): Assets/Queues/Runs are no longer their
              own top-level nav items -- per the user's own request, each now lives as a horizontal
              tab inside its owning Project (see ProjectsPage.tsx), so "Build"/"Automation"
              would otherwise collapse to zero or one item each. What remains is flatter: Design
              (author a workflow visually), Projects (the one place to reach a project's own
              Workflows/Assets/Queues/Runs tabs), Maintain (HITL Approvals, deliberately still
              cross-project - see ProjectContext.tsx's own header), Admin (platform-level setup).
              The standalone /assets, /queues, /runs routes still exist and still work unfiltered
              (AssetsPage/QueuesPage/RunListPage's own `projectId` prop defaults to null) - only
              their sidebar entries moved, nothing was deleted.
            */}
            <NavGroup label="Design" collapsed={collapsed}>
              <NavItem to="/workflow-studio" label="Workflow Studio" icon={<IconStudio size={18} />} collapsed={collapsed} />
            </NavGroup>

            <NavGroup label="Projects" collapsed={collapsed}>
              <NavItem to="/projects" label="Projects" icon={<IconProjects size={18} />} collapsed={collapsed} />
            </NavGroup>

            <NavGroup label="Maintain" collapsed={collapsed}>
              <NavItem to="/approvals" label="Approvals" icon={<IconApprovals size={18} />} collapsed={collapsed} />
            </NavGroup>

            <NavGroup label="Admin" collapsed={collapsed}>
              <NavItem to="/personas" label="Personas" icon={<IconPersonas size={18} />} collapsed={collapsed} />
            </NavGroup>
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

          {session && (
            <div className={`flex items-center gap-2.5 border-t border-line px-3 py-3 ${collapsed ? 'justify-center px-2' : ''}`}>
              <span
                className="flex h-8 w-8 flex-none items-center justify-center rounded-full bg-accent-tint font-display text-sm font-semibold text-accent"
                aria-hidden="true"
              >
                {initial}
              </span>
              {!collapsed && (
                <div className="min-w-0 flex-1">
                  {/* Falls back to the raw id (the only thing this shell had before
                      GET /api/v1/session/me existed) while the lookup is in flight or if it
                      fails -- never a blank label. The full id stays available on hover via
                      `title`, same as the tenant badge below. */}
                  <div className="truncate text-sm font-medium text-ink" title={session.userId}>
                    {userDisplayName ?? session.userId}
                  </div>
                  <div className="truncate text-xs text-ink-muted">{session.role}</div>
                </div>
              )}
              <button
                type="button"
                onClick={signOut}
                aria-label="Sign out"
                title="Sign out"
                className="flex-none rounded-md p-1.5 text-ink-muted hover:bg-surface-2 hover:text-danger"
              >
                <IconSignOut size={16} />
              </button>
            </div>
          )}
        </aside>

        <div className="flex flex-1 min-h-0 flex-col">
          <header className="flex items-center justify-between border-b border-line bg-surface px-6 py-3">
            <div className="flex items-center gap-2 text-sm">
              {tenantId && (
                <span
                  className="inline-flex items-center gap-1.5 rounded-full border border-line bg-surface-2 px-2.5 py-1 text-xs text-ink-soft"
                  title={`Current tenant (${tenantId})`}
                >
                  <span className="h-1.5 w-1.5 rounded-full bg-success" aria-hidden="true" />
                  {/* Falls back to the raw id while the GET /api/v1/session/me lookup is in
                      flight or if it fails -- see the sidebar user label just above for the
                      identical fallback reasoning. */}
                  {tenantName ?? tenantId}
                </span>
              )}
            </div>
            {/* Top-right project selector, per the user's own request - shared across Workflow
                Studio and this header; see ProjectDropdown.tsx's own header. */}
            <ProjectDropdown />
          </header>

          <main id="main-content" className="flex-1 min-h-0 overflow-y-auto p-6">
            <Outlet />
          </main>
        </div>
      </div>
    </div>
  );
}
