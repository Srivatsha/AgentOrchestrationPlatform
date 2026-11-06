// File: aiEditPreview.test.ts
// Proves the preview card's pure logic: change descriptions read naturally (by node NAME, including
// nodes added earlier in the same batch), and any checked SUBSET is re-validated with the same
// rules as the full batch - including reachability - with error numbering matching the card.

import { describe, expect, it } from 'vitest';
import type { INodeTypeDefinition } from '../nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import { describeAiOperations, validateSelection } from './aiEditPreview';
import type { AiGraphOperation } from './aiWorkflowEditParser';

function def(typeId: string, displayName: string): INodeTypeDefinition {
  return { typeId, category: 'action', displayName, getPropertySchema: () => ({}), validate: () => [] };
}

const nodeTypes: NodeTypeRegistry = new Map([
  ['decision', def('decision', 'Decision')],
  ['toolkit.http', def('toolkit.http', 'HTTP Request')],
]);

const graph: WorkflowGraph = {
  startNodeId: 'start',
  nodes: [
    { nodeId: 'start', nodeType: 'terminal', displayName: 'Start', properties: {} },
    { nodeId: 'fetch', nodeType: 'toolkit.http', displayName: 'Fetch rate', properties: {} },
  ],
  edges: [{ edgeId: 'e1', fromNodeId: 'start', toNodeId: 'fetch', conditionType: 'Always' }],
};

const ops: AiGraphOperation[] = [
  { op: 'add_node', nodeId: 'check', nodeType: 'decision', displayName: 'Check amount' },
  { op: 'add_edge', fromNodeId: 'fetch', toNodeId: 'check', conditionType: 'OnSuccess' },
  { op: 'update_node', nodeId: 'fetch', properties: { Url: 'https://x' } },
];

describe('describeAiOperations', () => {
  it('writes human-readable lines, resolving names including nodes added earlier in the batch', () => {
    expect(describeAiOperations(ops, graph, nodeTypes)).toEqual([
      'Add node "Check amount" (Decision)',
      'Connect Fetch rate → Check amount (OnSuccess)',
      'Set ⚠ Url = "https://x" on "Fetch rate"',
    ]);
  });

  it('describes remove, disconnect, start and rename changes and omits the condition for Always', () => {
    const lines = describeAiOperations(
      [
        { op: 'add_edge', fromNodeId: 'start', toNodeId: 'fetch', conditionType: 'Always' },
        { op: 'remove_node', nodeId: 'fetch' },
        { op: 'remove_edge', edgeId: 'e1' },
        { op: 'set_start_node', nodeId: 'fetch' },
        { op: 'update_node', nodeId: 'fetch', displayName: 'Get rate' },
      ],
      graph,
      nodeTypes,
    );
    expect(lines).toEqual([
      'Connect Start → Fetch rate',
      'Remove node "Fetch rate"',
      'Disconnect Start → Fetch rate',
      'Make "Fetch rate" the start node',
      'Rename "Fetch rate" to "Get rate"',
    ]);
  });

  it('never throws on an unknown id or op', () => {
    expect(describeAiOperations([{ op: 'remove_node', nodeId: 'ghost' }, { op: 'bogus' } as unknown as AiGraphOperation], graph, nodeTypes)).toEqual([
      'Remove node "ghost"',
      'Unrecognised change',
    ]);
  });
});

describe('validateSelection', () => {
  it('is empty when nothing is checked', () => {
    expect(validateSelection(ops, new Set(), graph, nodeTypes).kind).toBe('empty');
  });

  it('accepts the full set and a valid subset, returning only the chosen actions in order', () => {
    expect(validateSelection(ops, new Set([0, 1, 2]), graph, nodeTypes).kind).toBe('ok');
    const subset = validateSelection(ops, new Set([2]), graph, nodeTypes);
    expect(subset.kind).toBe('ok');
    if (subset.kind !== 'ok') return;
    expect(subset.actions).toEqual([{ type: 'UPDATE_NODE_PROPERTIES', nodeId: 'fetch', properties: { Url: 'https://x' }, displayName: undefined }]);
  });

  it('rejects an edge whose node was deselected, labelling the error with the ORIGINAL operation number', () => {
    const result = validateSelection(ops, new Set([1, 2]), graph, nodeTypes);
    expect(result.kind).toBe('invalid');
    if (result.kind !== 'invalid') return;
    expect(result.errors[0]).toContain('Operation 2');
    expect(result.errors[0]).toContain('check');
  });

  it('rejects a subset that adds a node nothing connects to (the reachability rule applies to subsets too)', () => {
    const result = validateSelection(ops, new Set([0]), graph, nodeTypes);
    expect(result.kind).toBe('invalid');
    if (result.kind !== 'invalid') return;
    expect(result.errors[0]).toContain('no path from the start node');
  });
});
