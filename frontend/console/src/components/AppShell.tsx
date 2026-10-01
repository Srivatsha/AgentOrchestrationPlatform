/**
 * File: AppShell.tsx
 * The authenticated app's chrome: a top bar (tenant/session/sign-out) plus a left nav. Kept as
 * one shell component (rather than scattering nav links across every page) so the product reads
 * as one consistent console no matter which route is active, and so keyboard focus order is
 * predictable (skip link -> nav -> page content) on every page.
 */
import { NavLink, Outlet } from 'react-router-dom';
import { useAuth } from '../auth/AuthContext';
import { useTenantId } from '../auth/TenantContext';

/** One left-nav link, active-state-aware. */
function NavItem({ to, label }: { to: string; label: string }) {
  return (
    <NavLink
      to={to}
      className={({ isActive }) =>
        `block rounded-sm px-3 py-2 text-sm font-medium ${
          isActive ? 'bg-accent-tint text-accent' : 'text-ink-soft hover:bg-surface-2 hover:text-ink'
        }`
      }
    >
      {label}
    </NavLink>
  );
}

/** Renders the authenticated shell around whatever route is active (`<Outlet />`). */
export function AppShell() {
  const { session, signOut } = useAuth();
  const tenantId = useTenantId();

  return (
    <div className="min-h-screen flex flex-col">
      <a
        href="#main-content"
        className="sr-only focus:not-sr-only focus:absolute focus:z-50 focus:m-2 focus:rounded-sm focus:bg-accent focus:px-3 focus:py-2 focus:text-accent-ink"
      >
        Skip to main content
      </a>

      <header className="flex items-center justify-between border-b border-line bg-surface px-4 py-2">
        <div className="flex items-center gap-3">
          <span className="font-display font-semibold text-ink">Agent Orchestration Console</span>
          {tenantId && (
            <span className="font-mono text-xs text-ink-muted" title="Current tenant">
              tenant: {tenantId}
            </span>
          )}
        </div>
        {session && (
          <div className="flex items-center gap-3 text-sm">
            <span className="text-ink-soft">
              {session.userId} <span className="text-ink-muted">({session.role})</span>
            </span>
            <button
              type="button"
              onClick={signOut}
              className="rounded-sm border border-border px-2 py-1 text-xs font-medium text-ink-soft hover:bg-surface-2"
            >
              Sign out
            </button>
          </div>
        )}
      </header>

      <div className="flex flex-1">
        <nav aria-label="Primary" className="w-48 flex-none border-r border-line bg-surface px-2 py-4 flex flex-col gap-1">
          <NavItem to="/runs" label="Runs" />
          <NavItem to="/approvals" label="Approvals" />
        </nav>

        <main id="main-content" className="flex-1 p-6 bg-bg">
          <Outlet />
        </main>
      </div>
    </div>
  );
}
