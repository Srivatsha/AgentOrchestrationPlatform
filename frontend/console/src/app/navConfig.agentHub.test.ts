/**
 * File: navConfig.agentHub.test.ts
 * Added 2026-11-13 (build-library-console). Build > Agent Hub sits after Workflow Studio in the Build group, opens
 * `/agent-hub`, and shows only to users holding agents.view (UX only; the route guard and the server also check).
 */
import { describe, expect, it } from 'vitest';
import { NAV_GROUPS } from './navConfig';
import { visibleNavGroups } from './navVisibility';

/** The link labels of the Build group for the given codes. */
function buildLabels(codes: string[]): string[] {
  return visibleNavGroups(NAV_GROUPS, codes).find((g) => g.key === 'build')!.items.map((i) => i.label);
}

describe('Build > Agent Hub nav entry', () => {
  it('is in the Build group after Workflow Studio and links to /agent-hub', () => {
    expect(buildLabels(['workflows.view', 'agents.view'])).toEqual(['Workflow Studio', 'Agent Hub']);
    expect(NAV_GROUPS.find((g) => g.key === 'build')!.items.find((i) => i.label === 'Agent Hub')!.to).toBe('/agent-hub');
  });

  it('is hidden without agents.view', () => {
    expect(buildLabels(['workflows.view'])).toEqual(['Workflow Studio']);
  });

  it('is never named Library or Marketplace', () => {
    const labels = NAV_GROUPS.flatMap((g) => g.items.map((i) => i.label.toLowerCase()));
    expect(labels.some((l) => l.includes('library') || l.includes('marketplace'))).toBe(false);
  });
});
