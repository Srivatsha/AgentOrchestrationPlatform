// File: aiWorkflowEditParser.test.ts
// Proves parseAiWorkflowEditBlock's own documented contract: extract -> parse -> validate every
// operation against the live graph/node-type registry -> apply NOTHING if any operation is
// invalid, otherwise return the equivalent real GraphAction list. Entirely pure-logic, no React/
// network - a fake two-entry NodeTypeRegistry stands in for the real connector-catalog-backed one.

import { describe, expect, it } from 'vitest';
import type { INodeTypeDefinition, JsonSchema } from '../nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import { describeNodeTypesForPrompt, parseAiWorkflowEditBlock } from './aiWorkflowEditParser';

function fakeNodeType(
  typeId: string,
  category: INodeTypeDefinition['category'] = 'action',
  options?: { readonly propertySchema?: JsonSchema; readonly outputSchema?: JsonSchema },
): INodeTypeDefinition {
  return {
    typeId,
    category,
    displayName: typeId,
    getPropertySchema: () => options?.propertySchema ?? {},
    getOutputSchema: options?.outputSchema ? () => options.outputSchema as JsonSchema : undefined,
    validate: () => [],
  };
}

const nodeTypes: NodeTypeRegistry = new Map([
  ['decision', fakeNodeType('decision', 'decision')],
  ['toolkit.http', fakeNodeType('toolkit.http', 'action')],
]);

const baseGraph: WorkflowGraph = {
  startNodeId: 'start',
  nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start / End', properties: {} }],
  edges: [],
};

function wrap(json: unknown): string {
  return `Here's what I'd do:\n\`\`\`workflow-operations\n${JSON.stringify(json)}\n\`\`\`\nLet me know if you want changes.`;
}

describe('parseAiWorkflowEditBlock', () => {
  it('returns { kind: "none" } for an ordinary reply with no operations block', () => {
    const result = parseAiWorkflowEditBlock('The Start/End node is where execution begins and ends.', baseGraph, nodeTypes);
    expect(result).toEqual({ kind: 'none' });
  });

  it('returns { kind: "invalid" } for malformed JSON inside the block, applying nothing', () => {
    const result = parseAiWorkflowEditBlock('```workflow-operations\n{not valid json\n```', baseGraph, nodeTypes);
    expect(result.kind).toBe('invalid');
  });

  it('parses a valid add_node + add_edge batch into the equivalent real GraphActions', () => {
    const reply = wrap([
      { op: 'add_node', nodeId: 'check_input', nodeType: 'decision', displayName: 'Input valid?' },
      { op: 'add_edge', fromNodeId: 'start', toNodeId: 'check_input', conditionType: 'Always' },
    ]);

    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);

    expect(result.kind).toBe('applicable');
    if (result.kind !== 'applicable') return;
    expect(result.actions).toEqual([
      { type: 'ADD_NODE', node: { nodeId: 'check_input', nodeType: 'decision', displayName: 'Input valid?', properties: {} } },
      { type: 'ADD_EDGE', edge: { edgeId: expect.any(String), fromNodeId: 'start', toNodeId: 'check_input', conditionType: 'Always' } },
    ]);
    expect(result.summary).toContain('1 node');
    expect(result.summary).toContain('1 edge');
  });

  it('rejects an unknown node type and applies nothing', () => {
    const reply = wrap([{ op: 'add_node', nodeId: 'n1', nodeType: 'not-a-real-type' }]);
    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);
    expect(result.kind).toBe('invalid');
    if (result.kind !== 'invalid') return;
    expect(result.errors[0]).toContain('not-a-real-type');
  });

  it('rejects an edge referencing a node that does not exist, applying NOTHING from the batch (not even the valid earlier operation)', () => {
    const reply = wrap([
      { op: 'add_node', nodeId: 'n1', nodeType: 'decision' },
      { op: 'add_edge', fromNodeId: 'n1', toNodeId: 'does_not_exist', conditionType: 'Always' },
    ]);
    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);
    expect(result.kind).toBe('invalid');
  });

  it('allows a later operation in the SAME batch to reference a node added by an earlier operation', () => {
    const reply = wrap([
      { op: 'add_node', nodeId: 'n1', nodeType: 'decision' },
      { op: 'add_node', nodeId: 'n2', nodeType: 'toolkit.http' },
      { op: 'add_edge', fromNodeId: 'n1', toNodeId: 'n2' },
      { op: 'set_start_node', nodeId: 'n1' },
    ]);
    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);
    expect(result.kind).toBe('applicable');
    if (result.kind !== 'applicable') return;
    expect(result.actions.some((a) => a.type === 'SET_START_NODE' && a.nodeId === 'n1')).toBe(true);
  });

  it('rejects a batch that chains new nodes to each other but never wires the first one back to the existing start node (the real reported failure: a 5-node chain built with no edge from "start")', () => {
    const reply = wrap([
      { op: 'add_node', nodeId: 'should_continue', nodeType: 'decision' },
      { op: 'add_node', nodeId: 'fetch_rate', nodeType: 'toolkit.http' },
      { op: 'add_edge', fromNodeId: 'should_continue', toNodeId: 'fetch_rate', conditionType: 'OnSuccess' },
      // Note: no add_edge from "start" to "should_continue" - exactly the real, reported bug.
    ]);
    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);
    expect(result.kind).toBe('invalid');
    if (result.kind !== 'invalid') return;
    expect(result.errors[0]).toContain('should_continue');
    expect(result.errors[0]).toContain('no path from the start node');
  });

  it('accepts the same chain once the first new node IS wired from start', () => {
    const reply = wrap([
      { op: 'add_node', nodeId: 'should_continue', nodeType: 'decision' },
      { op: 'add_node', nodeId: 'fetch_rate', nodeType: 'toolkit.http' },
      { op: 'add_edge', fromNodeId: 'start', toNodeId: 'should_continue' },
      { op: 'add_edge', fromNodeId: 'should_continue', toNodeId: 'fetch_rate', conditionType: 'OnSuccess' },
    ]);
    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);
    expect(result.kind).toBe('applicable');
  });

  it('does not reject a batch over an UNRELATED pre-existing disconnected node already in the graph (e.g. from "Add disconnected node") - only this batch\'s own new nodes are checked', () => {
    const graphWithOrphan: WorkflowGraph = {
      startNodeId: 'start',
      nodes: [
        { nodeId: 'start', nodeType: 'terminal', properties: {} },
        { nodeId: 'orphan', nodeType: 'decision', properties: {} }, // pre-existing, already disconnected, not this batch's concern
      ],
      edges: [],
    };
    const reply = wrap([
      { op: 'add_node', nodeId: 'new_step', nodeType: 'toolkit.http' },
      { op: 'add_edge', fromNodeId: 'start', toNodeId: 'new_step' },
    ]);
    const result = parseAiWorkflowEditBlock(reply, graphWithOrphan, nodeTypes);
    expect(result.kind).toBe('applicable');
  });

  it('auto-renames a proposed nodeId that collides with an existing node, and remaps later references to it within the same batch', () => {
    // Collides with a non-start pre-existing node ("check"), not "start" itself: once a batch
    // renames a colliding id, idRemap makes EVERY later reference to that literal id in the SAME
    // batch resolve to the new, renamed node - there is no way for the same batch to still refer
    // back to the original node under that id. Colliding with "start" specifically would make it
    // impossible for this same test to also wire the new node back to the graph's real start node
    // (needed since parseAiWorkflowEditBlock now also rejects a batch whose own new nodes end up
    // unreachable from start - see the reachability tests above).
    const graphWithExtraNode: WorkflowGraph = {
      startNodeId: 'start',
      nodes: [
        { nodeId: 'start', nodeType: 'terminal', properties: {} },
        { nodeId: 'check', nodeType: 'decision', properties: {} },
      ],
      edges: [],
    };
    const reply = wrap([
      { op: 'add_node', nodeId: 'check', nodeType: 'decision', displayName: 'Collides with the existing "check" node' },
      { op: 'add_edge', fromNodeId: 'check', toNodeId: 'check', conditionType: 'Always' }, // refers to the PROPOSED "check" (the new node), not the pre-existing one
      { op: 'add_edge', fromNodeId: 'start', toNodeId: 'check', conditionType: 'Always' }, // wires the new (renamed) node to the real start - "check" here resolves via the SAME remap
    ]);

    const result = parseAiWorkflowEditBlock(reply, graphWithExtraNode, nodeTypes);

    expect(result.kind).toBe('applicable');
    if (result.kind !== 'applicable') return;
    const addNodeAction = result.actions.find((a) => a.type === 'ADD_NODE');
    expect(addNodeAction).toBeDefined();
    if (addNodeAction?.type !== 'ADD_NODE') return;
    expect(addNodeAction.node.nodeId).not.toBe('check'); // renamed, since "check" already exists

    const selfLoopEdge = result.actions.find((a) => a.type === 'ADD_EDGE' && a.edge.fromNodeId === a.edge.toNodeId);
    expect(selfLoopEdge).toBeDefined();
    if (selfLoopEdge?.type !== 'ADD_EDGE') return;
    // Both ends resolve to the NEWLY-added (renamed) node, proving the remap worked - not the
    // pre-existing "check" node the proposed id collided with.
    expect(selfLoopEdge.edge.fromNodeId).toBe(addNodeAction.node.nodeId);
    expect(selfLoopEdge.edge.toNodeId).toBe(addNodeAction.node.nodeId);
  });

  it('parses update_node, remove_node, and remove_edge against an existing graph', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'start',
      nodes: [
        { nodeId: 'start', nodeType: 'terminal', properties: {} },
        { nodeId: 'dead_end', nodeType: 'decision', properties: {} },
      ],
      edges: [{ edgeId: 'e1', fromNodeId: 'start', toNodeId: 'dead_end', conditionType: 'Always' }],
    };
    const reply = wrap([
      { op: 'update_node', nodeId: 'start', displayName: 'Begin', properties: { Note: 'x' } },
      { op: 'remove_edge', edgeId: 'e1' },
      { op: 'remove_node', nodeId: 'dead_end' },
    ]);

    const result = parseAiWorkflowEditBlock(reply, graph, nodeTypes);

    expect(result.kind).toBe('applicable');
    if (result.kind !== 'applicable') return;
    expect(result.actions).toEqual([
      { type: 'UPDATE_NODE_PROPERTIES', nodeId: 'start', properties: { Note: 'x' }, displayName: 'Begin' },
      { type: 'REMOVE_EDGE', edgeId: 'e1' },
      { type: 'REMOVE_NODE', nodeId: 'dead_end' },
    ]);
  });

  it('rejects remove_edge referencing an edgeId that does not exist', () => {
    const reply = wrap([{ op: 'remove_edge', edgeId: 'not-a-real-edge' }]);
    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);
    expect(result.kind).toBe('invalid');
  });

  it('defaults an omitted or unrecognized conditionType to "Always"', () => {
    const reply = wrap([
      { op: 'add_node', nodeId: 'n1', nodeType: 'decision' },
      { op: 'add_edge', fromNodeId: 'start', toNodeId: 'n1' }, // conditionType omitted
    ]);
    const result = parseAiWorkflowEditBlock(reply, baseGraph, nodeTypes);
    expect(result.kind).toBe('applicable');
    if (result.kind !== 'applicable') return;
    const addEdgeAction = result.actions.find((a) => a.type === 'ADD_EDGE');
    if (addEdgeAction?.type !== 'ADD_EDGE') throw new Error('expected an ADD_EDGE action');
    expect(addEdgeAction.edge.conditionType).toBe('Always');
  });
});

describe('describeNodeTypesForPrompt', () => {
  it('lists every registered type id, generated live from the registry rather than hardcoded', () => {
    const description = describeNodeTypesForPrompt(nodeTypes);
    expect(description).toContain('"decision"');
    expect(description).toContain('"toolkit.http"');
  });

  it('splits a node type\'s properties into inputs/config sections by their declared role, and appends an outputs section when getOutputSchema is defined', () => {
    const registryWithRoles: NodeTypeRegistry = new Map([
      [
        'toolkit.http',
        fakeNodeType('toolkit.http', 'action', {
          propertySchema: {
            Url: { type: 'string', title: 'URL', required: true, role: 'input' },
            Method: { type: 'enum', title: 'Method', role: 'config', enumValues: ['GET', 'POST'] },
          },
          outputSchema: {
            StatusCode: { type: 'number', title: 'Status code', role: 'output' },
          },
        }),
      ],
    ]);

    const description = describeNodeTypesForPrompt(registryWithRoles);

    expect(description).toContain('inputs: Url (required): string');
    expect(description).toContain('config: Method: enum one of [GET, POST]');
    expect(description).toContain('outputs: StatusCode: number');
  });

  it('omits an outputs section entirely for a node type with no getOutputSchema (e.g. a pure router like decision)', () => {
    const registryNoOutput: NodeTypeRegistry = new Map([
      [
        'decision',
        fakeNodeType('decision', 'decision', {
          propertySchema: {
            Field: { type: 'string', title: 'Field', required: true, role: 'input' },
          },
        }),
      ],
    ]);

    const description = describeNodeTypesForPrompt(registryNoOutput);

    expect(description).toContain('inputs: Field (required): string');
    expect(description).not.toContain('outputs:');
  });
});
