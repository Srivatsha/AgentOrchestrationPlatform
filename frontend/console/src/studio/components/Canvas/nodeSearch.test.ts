// File: nodeSearch.test.ts
// Proves the canvas node-search ranking and limits.

import { describe, expect, it } from 'vitest';
import type { GraphNode } from '../../domain/types';
import { searchNodes } from './nodeSearch';

const nodes: GraphNode[] = [
  { nodeId: 'n1', nodeType: 'agent.run', displayName: 'Re-validate invoice', properties: {} },
  { nodeId: 'n2', nodeType: 'harness.turn', displayName: 'Validate invoice', properties: {} },
  { nodeId: 'n3', nodeType: 'terminal', properties: {} },
  { nodeId: 'validator_9', nodeType: 'agent.run', displayName: 'Notify', properties: {} },
];

describe('searchNodes', () => {
  it('ranks label-prefix before label-contains before id/type matches, stable within a rank', () => {
    expect(searchNodes(nodes, 'validate').map((r) => r.nodeId)).toEqual(['n2', 'n1']);
    expect(searchNodes(nodes, 'valid').map((r) => r.nodeId)).toEqual(['n2', 'n1', 'validator_9']);
  });

  it('is case-insensitive and matches node type and falls back to id as label', () => {
    expect(searchNodes(nodes, 'HARNESS').map((r) => r.nodeId)).toEqual(['n2']);
    expect(searchNodes(nodes, 'n3')[0]).toEqual({ nodeId: 'n3', label: 'n3', nodeType: 'terminal' });
  });

  it('returns nothing for an empty or whitespace query, and respects the limit', () => {
    expect(searchNodes(nodes, '')).toEqual([]);
    expect(searchNodes(nodes, '   ')).toEqual([]);
    expect(searchNodes(nodes, 'a', 2)).toHaveLength(2);
  });
});
