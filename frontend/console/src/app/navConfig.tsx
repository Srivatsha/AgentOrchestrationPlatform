/**
 * File: navConfig.tsx
 * The left nav's ONE definition: an ordered list of groups, each an ordered list of links. The
 * shell renders whatever is here, so adding a group is adding an entry to `NAV_GROUPS` and nothing
 * else (`build-release-console` added the "Release" group with Environments between "Build" and
 * "Execution" by adding one object here; AppShell needed no change).
 *
 * Grouping is the owner's decision of 2026-11-07: Overview / Build / Release / Execution / Configure. Project
 * tabs (Workflows, Assets, Queues, Runs) still exist inside a project; the standalone Runs page is the
 * cross-project view and carries an explicit "All projects" filter.
 *
 * Updated 2026-11-25 (build-setup-getting-started): Configure gains Connections (connections, Advanced definitions, email intakes), moved out of Agent Hub; it shows to holders of connectors.manage.
 * Updated 2026-11-25 (starter agents 2): Connections also shows to holders of connectors.publish (the Approver persona), who get read-only pages plus Approve.
 * Updated 2026-12-02 (build-access-page): Configure's Users and Personas items became one item, Access (/access).
 * Updated 2026-11-15 (build-console-nav-consolidation): Queues and Assets left the nav (owner decision). Queues are a tab of
 * Runs; assets live under Projects, with a "Shared" entry for tenant-wide ones. The old /queues and /assets routes redirect.
 */
import type { ReactNode } from 'react';
import {
  IconAgentHub,
  IconApprovals,
  IconConnections,
  IconDashboard,
  IconModels,
  IconPersonas,
  IconProjects,
  IconRelease,
  IconRuns,
  IconStudio,
} from '@/shared/ui/icons';
import { PERMISSIONS } from '@/features/auth/permissions';

/** One link in the left nav. */
export interface NavItemDef {
  /** The route this link opens. */
  readonly to: string;
  /** Visible label (also the tooltip when the nav is collapsed). */
  readonly label: string;
  /** Renders the 18px icon. A function so this file stays data, not pre-built elements. */
  readonly icon: (size: number) => ReactNode;
  /** When set, only users holding this permission code see the link (UX only; the server still decides). Omitted means everyone signed in. */
  readonly permission?: string;
  /** When set instead of `permission`, users holding any one of these codes see the link (Connections: connectors.manage or connectors.publish). */
  readonly anyPermission?: readonly string[];
  /** True when the page reads the project scope, so the link carries the current `?projectId=` (owner decision 2026-11-11). */
  readonly scoped?: boolean;
}

/** A labelled group of links. */
export interface NavGroupDef {
  /** Stable identity, used as the React key and by tests. */
  readonly key: string;
  /** The small-caps section header. */
  readonly label: string;
  readonly items: readonly NavItemDef[];
}

/** The nav, top to bottom. */
export const NAV_GROUPS: readonly NavGroupDef[] = [
  {
    key: 'overview',
    label: 'Overview',
    items: [{ to: '/dashboard', label: 'Dashboard', icon: (size) => <IconDashboard size={size} />, permission: PERMISSIONS.runsView, scoped: true }],
  },
  {
    key: 'build',
    label: 'Build',
    items: [
      { to: '/workflow-studio', label: 'Workflow Studio', icon: (size) => <IconStudio size={size} />, permission: PERMISSIONS.workflowsView, scoped: true },
      // Agent Hub (build-library-console): agents, templates, tools and node types (connections moved to Configure). Shown to holders of agents.view.
      { to: '/agent-hub', label: 'Agent Hub', icon: (size) => <IconAgentHub size={size} />, permission: PERMISSIONS.agentsView, scoped: true },
    ],
  },
  {
    key: 'release',
    label: 'Release',
    items: [{ to: '/release/environments', label: 'Environments', icon: (size) => <IconRelease size={size} />, permission: PERMISSIONS.workflowsView, scoped: true }],
  },
  {
    key: 'execution',
    label: 'Execution',
    items: [
      { to: '/runs', label: 'Runs', icon: (size) => <IconRuns size={size} />, permission: PERMISSIONS.runsView, scoped: true },
      { to: '/approvals', label: 'Approvals', icon: (size) => <IconApprovals size={size} />, permission: PERMISSIONS.approvalsResolve },
    ],
  },
  {
    key: 'configure',
    label: 'Configure',
    items: [
      { to: '/projects', label: 'Projects', icon: (size) => <IconProjects size={size} />, scoped: true },
      // Connections (build-setup-getting-started, owner 2026-11-25): moved here from Agent Hub; tenant and project admins, i.e. holders of connectors.manage, or connectors.publish for the read-only approve view.
      { to: '/connections', label: 'Connections', icon: (size) => <IconConnections size={size} />, anyPermission: [PERMISSIONS.connectorsManage, PERMISSIONS.connectorsPublish], scoped: true },
      // Access (build-access-page, owner 2026-12-02): replaces Users and Personas; tabs People, Roles and permissions, Approval rule. Open to everyone signed in; email and status inside need personas.manage.
      { to: '/access', label: 'Access', icon: (size) => <IconPersonas size={size} /> },
      { to: '/models', label: 'Models', icon: (size) => <IconModels size={size} />, permission: PERMISSIONS.llmSettingsManage },
    ],
  },
];
