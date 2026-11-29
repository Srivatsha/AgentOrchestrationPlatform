// File: projectContext.realRegistry.test.ts
// Added 2026-11-29 (build-capability-catalog-and-assistant). Runs by-name resolution against the REAL node type registry (buildNodeTypeRegistry), not a fake entry:
// every property key in NAMED_REFERENCE_TABLE must exist in the real node type's schema, and queue.add_item / queue.read_items resolve a queue NAME in QueueId to
// that queue's id, while a foreign-project queue name is refused.

import { describe, expect, it } from 'vitest';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import type { AiGraphOperation } from './aiWorkflowEditParser';
import { NAMED_REFERENCE_TABLE, resolveNamedReferences, type ProjectContextData } from './projectContext';

const OWN_QUEUE_ID = '11111111-aaaa-4aaa-8aaa-111111111111';
const FOREIGN_QUEUE_ID = '99999999-eeee-4eee-8eee-999999999999';

const graph: WorkflowGraph = { startNodeId: 'start', nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start', properties: {} }], edges: [] };

/** The open project's context: one queue. The foreign project's queue ("Other Team Queue") is deliberately absent. */
const data: ProjectContextData = {
  queues: [{ id: OWN_QUEUE_ID, name: 'Invoice Exceptions' }],
  agents: [],
  tools: [],
  connections: [],
  assets: [],
};

/** An add_node of the given type with a QueueId value. */
function addNode(nodeType: string, queue: string): AiGraphOperation {
  return { op: 'add_node', nodeId: 'n1', nodeType, properties: { QueueId: queue } };
}

describe('by-name resolution against the real registry', () => {
  const registry = buildNodeTypeRegistry([]);

  it('has every NAMED_REFERENCE_TABLE type and key in the real registry schemas', () => {
    for (const [typeId, keys] of Object.entries(NAMED_REFERENCE_TABLE)) {
      const definition = registry.get(typeId);
      expect(definition, `${typeId} registered`).toBeDefined();
      const schema = definition!.getPropertySchema();
      for (const key of Object.keys(keys)) expect(Object.keys(schema), `${typeId}.${key}`).toContain(key);
    }
  });

  for (const typeId of ['queue.add_item', 'queue.read_items']) {
    it(`resolves a queue name in QueueId to the queue id on real ${typeId}`, () => {
      expect(registry.has(typeId)).toBe(true);
      const result = resolveNamedReferences([addNode(typeId, 'Invoice Exceptions')], data, graph);
      const props = (result.operations[0] as { properties: Record<string, unknown> }).properties;
      expect(props.QueueId).toBe(OWN_QUEUE_ID);
    });

    it(`refuses a foreign-project queue name and a foreign id on real ${typeId}`, () => {
      const byName = resolveNamedReferences([addNode(typeId, 'Other Team Queue')], data, graph);
      expect((byName.operations[0] as { properties: Record<string, unknown> }).properties).toEqual({});
      expect(byName.notes[0]?.kind).toBe('refused');
      const byId = resolveNamedReferences([addNode(typeId, FOREIGN_QUEUE_ID)], data, graph);
      expect((byId.operations[0] as { properties: Record<string, unknown> }).properties).toEqual({});
      expect(byId.notes[0]?.kind).toBe('refused');
      expect(JSON.stringify(byId)).not.toContain(FOREIGN_QUEUE_ID);
    });
  }
});
