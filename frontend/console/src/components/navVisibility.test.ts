/**
 * File: navVisibility.test.ts
 * Proves the nav hides Approvals from roles that cannot use them (UX only) and matches the server's
 * CanResolveApproval policy (Approver or Admin), against the real NAV_GROUPS definition.
 */
import { describe, expect, it } from 'vitest';
import { NAV_GROUPS } from './navConfig';
import { visibleNavGroups } from './navVisibility';
import { canUseApprovals } from '../auth/approvalAccess';

/** Flattens the visible labels for one role. */
function labelsFor(role: Parameters<typeof visibleNavGroups>[1]): string[] {
  return visibleNavGroups(NAV_GROUPS, role).flatMap((g) => g.items.map((i) => i.label));
}

describe('visibleNavGroups', () => {
  it.each(['Operator', 'Viewer'] as const)('hides Approvals from %s but keeps the rest', (role) => {
    const labels = labelsFor(role);
    expect(labels).not.toContain('Approvals');
    expect(labels).toEqual(expect.arrayContaining(['Dashboard', 'Runs', 'Queues']));
  });

  it.each(['Approver', 'Admin'] as const)('shows Approvals to %s', (role) => {
    expect(labelsFor(role)).toContain('Approvals');
  });

  it('hides role-restricted links when there is no session', () => {
    expect(labelsFor(undefined)).not.toContain('Approvals');
  });

  it('drops a group left with no visible link', () => {
    const groups = [{ key: 'x', label: 'X', items: [{ to: '/a', label: 'A', icon: () => null, roles: ['Admin'] as const }] }];
    expect(visibleNavGroups(groups, 'Viewer')).toEqual([]);
  });

  it('uses the same roles as the server policy for approval controls', () => {
    expect((['Operator', 'Viewer', 'Approver', 'Admin'] as const).map((r) => canUseApprovals(r))).toEqual([false, false, true, true]);
  });
});
