/**
 * File: navVisibility.test.ts
 * Proves the nav shows each gated link only to a user holding its permission code (UX only), against
 * the real NAV_GROUPS definition, and that no codes (loading or failed) hides every gated link.
 */
import { PERMISSIONS } from '@/features/auth/permissions';
import { describe, expect, it } from 'vitest';
import { NAV_GROUPS } from './navConfig';
import { visibleNavGroups } from './navVisibility';

const OPEN_READS = ['Projects', 'Access'];

/**
 * Flattens the visible labels for one set of codes.
 * @param codes The permission codes held, or undefined while unknown.
 */
function labelsFor(codes: readonly string[] | undefined): string[] {
  return visibleNavGroups(NAV_GROUPS, codes).flatMap((g) => g.items.map((i) => i.label));
}

describe('visibleNavGroups', () => {
  it('shows Approvals only with the approval-resolve permission', () => {
    expect(labelsFor([PERMISSIONS.runsView, PERMISSIONS.workflowsView])).not.toContain('Approvals');
    expect(labelsFor([PERMISSIONS.approvalsResolve])).toContain('Approvals');
  });

  it('shows Dashboard and Runs for the run-view permission, Studio and Environments for the workflow-view permission', () => {
    expect(labelsFor([PERMISSIONS.runsView])).toEqual(expect.arrayContaining(['Dashboard', 'Runs']));
    expect(labelsFor([PERMISSIONS.runsView])).not.toContain('Workflow Studio');
    expect(labelsFor([PERMISSIONS.workflowsView])).toEqual(expect.arrayContaining(['Workflow Studio', 'Environments']));
    expect(labelsFor([PERMISSIONS.workflowsView])).not.toContain('Dashboard');
  });

  it('keeps the open-read links for a user with no codes and hides every gated one', () => {
    expect(labelsFor([])).toEqual(OPEN_READS);
  });

  it('hides gated links while codes are unknown (loading or failed)', () => {
    expect(labelsFor(undefined)).toEqual(OPEN_READS);
  });

  it('shows one Access item to everyone, and no Users or Personas item to anyone', () => {
    for (const codes of [[], [PERMISSIONS.projectsManage], [PERMISSIONS.personasManage], undefined]) {
      const labels = labelsFor(codes);
      expect(labels.filter((l) => l === 'Access')).toHaveLength(1);
      expect(labels).not.toContain('Users');
      expect(labels).not.toContain('Personas');
    }
  });

  it('drops a group left with no visible link', () => {
    const groups = [{ key: 'x', label: 'X', items: [{ to: '/a', label: 'A', icon: () => null, permission: 'a.b' }] }];
    expect(visibleNavGroups(groups, ['c.d'])).toEqual([]);
  });
});
