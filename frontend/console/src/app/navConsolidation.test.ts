/**
 * File: navConsolidation.test.ts
 * Added 2026-11-15 (build-console-nav-consolidation). Proves the nav definition after the consolidation: Queues and Assets are gone,
 * Execution is Runs and Approvals, Configure is Projects, Users, Personas and Models, and the other groups are unchanged.
 */
import { describe, expect, it } from 'vitest';
import { NAV_GROUPS } from './navConfig';

/** The labels of one group, in order. */
function labels(key: string): string[] {
  return NAV_GROUPS.find((g) => g.key === key)?.items.map((i) => i.label) ?? [];
}

describe('nav after the consolidation', () => {
  it('has no Queues or Assets entries, and no /queues or /assets target', () => {
    const items = NAV_GROUPS.flatMap((g) => g.items);
    expect(items.map((i) => i.label)).not.toContain('Queues');
    expect(items.map((i) => i.label)).not.toContain('Assets');
    expect(items.map((i) => i.to)).not.toContain('/queues');
    expect(items.map((i) => i.to)).not.toContain('/assets');
  });

  it('lists Execution as Runs and Approvals, and Configure as Projects, Users, Personas, Models', () => {
    expect(labels('execution')).toEqual(['Runs', 'Approvals']);
    expect(labels('configure')).toEqual(['Projects', 'Connections', 'Users', 'Personas', 'Models']);
  });

  it('puts Connections in Configure (holders of connectors.manage or connectors.publish) and not in Agent Hub', () => {
    const item = NAV_GROUPS.find((g) => g.key === 'configure')!.items.find((i) => i.label === 'Connections')!;
    expect(item.to).toBe('/connections');
    expect(item.permission).toBeUndefined();
    expect(item.anyPermission).toEqual(['connectors.manage', 'connectors.publish']);
    expect(item.scoped).toBe(true);
  });

  it('leaves Overview, Build and Release unchanged', () => {
    expect(labels('overview')).toEqual(['Dashboard']);
    expect(labels('build')).toEqual(['Workflow Studio', 'Agent Hub']);
    expect(labels('release')).toEqual(['Environments']);
  });
});
