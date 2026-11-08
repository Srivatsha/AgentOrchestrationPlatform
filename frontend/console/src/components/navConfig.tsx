/**
 * File: navConfig.tsx
 * The left nav's ONE definition: an ordered list of groups, each an ordered list of links. The
 * shell renders whatever is here, so adding a group is adding an entry to `NAV_GROUPS` and nothing
 * else (`build-release-console` added the "Release" group with Environments between "Build" and
 * "Execution" by adding one object here; AppShell needed no change).
 *
 * Grouping is the owner's decision of 2026-11-07: Overview / Build / Release / Execution / Configure. Project
 * tabs (Workflows, Assets, Queues, Runs) still exist inside a project; the standalone Runs, Queues
 * and Assets pages are the cross-project views and carry an explicit "All projects" filter.
 */
import type { ReactNode } from 'react';
import {
  IconApprovals,
  IconAssets,
  IconDashboard,
  IconPersonas,
  IconProjects,
  IconQueues,
  IconRelease,
  IconRuns,
  IconStudio,
} from './icons';
import { PERMISSIONS } from '../auth/permissions';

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
    items: [{ to: '/dashboard', label: 'Dashboard', icon: (size) => <IconDashboard size={size} />, permission: PERMISSIONS.runsView }],
  },
  {
    key: 'build',
    label: 'Build',
    items: [{ to: '/workflow-studio', label: 'Workflow Studio', icon: (size) => <IconStudio size={size} />, permission: PERMISSIONS.workflowsView }],
  },
  {
    key: 'release',
    label: 'Release',
    items: [{ to: '/release/environments', label: 'Environments', icon: (size) => <IconRelease size={size} />, permission: PERMISSIONS.workflowsView }],
  },
  {
    key: 'execution',
    label: 'Execution',
    items: [
      { to: '/runs', label: 'Runs', icon: (size) => <IconRuns size={size} />, permission: PERMISSIONS.runsView },
      { to: '/approvals', label: 'Approvals', icon: (size) => <IconApprovals size={size} />, permission: PERMISSIONS.approvalsResolve },
      { to: '/queues', label: 'Queues', icon: (size) => <IconQueues size={size} /> },
    ],
  },
  {
    key: 'configure',
    label: 'Configure',
    items: [
      { to: '/projects', label: 'Projects', icon: (size) => <IconProjects size={size} /> },
      { to: '/assets', label: 'Assets', icon: (size) => <IconAssets size={size} /> },
      { to: '/personas', label: 'Personas', icon: (size) => <IconPersonas size={size} /> },
    ],
  },
];
