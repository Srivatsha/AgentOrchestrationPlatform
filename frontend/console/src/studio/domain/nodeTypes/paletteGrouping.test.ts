// File: paletteGrouping.test.ts
// The shared search + grouping used by NodePalette and AddNextNodeMenu.

import { describe, expect, it } from 'vitest';
import { groupNodeTypes, matchesQuery } from './paletteGrouping';
import { buildNodeTypeRegistry } from './registry';

const registry = buildNodeTypeRegistry(['HttpApi']);

describe('groupNodeTypes', () => {
  it('lists every registered type exactly once, under ordered sections', () => {
    const groups = groupNodeTypes(registry, '');
    expect(groups.map((g) => g.title)).toEqual(['Actions', 'Logic', 'Human', 'Flow control']);
    const ids = groups.flatMap((g) => g.definitions.map((d) => d.typeId));
    expect([...ids].sort()).toEqual([...registry.keys()].sort());
  });

  it('puts the flow-control types together', () => {
    const flow = groupNodeTypes(registry, '').find((g) => g.title === 'Flow control')!;
    expect(flow.definitions.map((d) => d.typeId)).toEqual(
      expect.arrayContaining(['wait.timer', 'parallel.fork', 'parallel.join', 'loop.foreach', 'workflow.call', 'terminal']),
    );
  });

  it('filters by display name, case-insensitively', () => {
    expect(groupNodeTypes(registry, 'WAIT / TIMER').flatMap((g) => g.definitions.map((d) => d.typeId))).toEqual(['wait.timer']);
    expect(groupNodeTypes(registry, 'WAIT').flatMap((g) => g.definitions.map((d) => d.typeId))).toContain('wait.timer');
  });

  it('matches on type id and on the sub-label', () => {
    expect(groupNodeTypes(registry, 'toolkit.http').flatMap((g) => g.definitions.map((d) => d.typeId))).toEqual(['toolkit.http']);
    expect(groupNodeTypes(registry, 'webhook').flatMap((g) => g.definitions.map((d) => d.typeId))).toContain('notify.webhook');
  });

  it('requires every word of a multi-word query to match', () => {
    expect(groupNodeTypes(registry, 'parallel join').flatMap((g) => g.definitions.map((d) => d.typeId))).toEqual(['parallel.join']);
  });

  it('can match a whole section by its title', () => {
    expect(groupNodeTypes(registry, 'human').flatMap((g) => g.definitions.map((d) => d.typeId))).toContain('approval.human');
  });

  it('drops empty sections and returns nothing for a query that matches nothing', () => {
    expect(groupNodeTypes(registry, 'zzzz-no-such-node')).toEqual([]);
    expect(groupNodeTypes(registry, 'decision').map((g) => g.title)).toEqual(['Logic']);
  });
});

describe('matchesQuery', () => {
  it('treats a blank query as match-all', () => {
    for (const d of registry.values()) expect(matchesQuery(d, '   ')).toBe(true);
  });
});
