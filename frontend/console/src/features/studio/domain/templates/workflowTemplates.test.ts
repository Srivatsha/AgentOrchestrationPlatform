// File: workflowTemplates.test.ts
// Every starter template must be real: known node types and zero blocking findings from the real
// GraphValidator. Also proves replacing the canvas is a single undo step and import validation rejects
// malformed, oversized and unknown-type input.

import { describe, expect, it } from 'vitest';
import { ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES, ATLAS_SAMPLE_GRAPH } from '../__fixtures__/atlasSampleGraph';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import { toSaveDraftHttpRequest } from '../serialization/graphDocumentMapper';
import { MAX_IMPORT_CHARS, parseGraphImport } from '../serialization/graphImport';
import { GraphValidator } from '../validation/GraphValidator';
import { createInitialHistory, graphHistoryReducer } from '../../state/graphHistoryReducer';
import { WORKFLOW_TEMPLATES } from './workflowTemplates';
import { buildReplaceGraphActions, isEmptyGraph } from './replaceGraph';

const registry = buildNodeTypeRegistry(ATLAS_SAMPLE_CATALOG_CONNECTOR_TYPES);
const validator = new GraphValidator(registry);
const knownTypes = new Set(registry.keys());

describe('workflow templates', () => {
  it('has unique ids and includes the atlas sample', () => {
    const ids = WORKFLOW_TEMPLATES.map((t) => t.id);
    expect(new Set(ids).size).toBe(ids.length);
    expect(WORKFLOW_TEMPLATES.some((t) => t.graph === ATLAS_SAMPLE_GRAPH)).toBe(true);
  });

  for (const template of WORKFLOW_TEMPLATES) {
    it(`"${template.id}" uses only registered node types and has no blocking validation issues`, () => {
      for (const node of template.graph.nodes) expect(knownTypes.has(node.nodeType), `${node.nodeId}:${node.nodeType}`).toBe(true);
      const blocking = validator.validate(template.graph).filter((i) => i.severity === 'blocking');
      expect(blocking.map((i) => `${i.code}:${i.nodeId ?? ''}`)).toEqual([]);
    });

    it(`"${template.id}" survives an export/import round trip`, () => {
      const { authorId: _a, ...wire } = toSaveDraftHttpRequest(template.graph, '');
      const result = parseGraphImport(JSON.stringify(wire), knownTypes);
      expect(result.ok).toBe(true);
    });
  }
});

describe('replacing the canvas', () => {
  it('is exactly one undo step and undo restores the previous graph', () => {
    const start = createInitialHistory(WORKFLOW_TEMPLATES[0].graph);
    const next = ATLAS_SAMPLE_GRAPH;
    const applied = graphHistoryReducer(start, { type: 'APPLY_BATCH', actions: buildReplaceGraphActions(start.present, next) });
    expect(applied.present.startNodeId).toBe(next.startNodeId);
    expect(applied.present.nodes.map((n) => n.nodeId).sort()).toEqual(next.nodes.map((n) => n.nodeId).sort());
    expect(applied.present.edges).toHaveLength(next.edges.length);
    expect(applied.past).toHaveLength(1);
    const undone = graphHistoryReducer(applied, { type: 'UNDO' });
    expect(undone.present).toEqual(start.present);
  });

  it('recognises the placeholder graph as empty and a built graph as not', () => {
    expect(isEmptyGraph({ startNodeId: 'start', nodes: [{ nodeId: 'start', nodeType: 'terminal', displayName: 'Start / End', properties: {} }], edges: [] })).toBe(true);
    expect(isEmptyGraph({ startNodeId: '', nodes: [], edges: [] })).toBe(true);
    expect(isEmptyGraph(WORKFLOW_TEMPLATES[0].graph)).toBe(false);
  });
});

describe('parseGraphImport', () => {
  const good = JSON.stringify({
    startNodeId: 'a',
    nodes: [{ nodeId: 'a', nodeType: 'terminal', properties: {} }],
    edges: [],
  });

  it('accepts a valid document', () => {
    const r = parseGraphImport(good, knownTypes);
    expect(r.ok).toBe(true);
  });

  it('rejects empty text, malformed JSON and non-objects', () => {
    expect(parseGraphImport('  ', knownTypes).ok).toBe(false);
    const bad = parseGraphImport('{not json', knownTypes);
    expect(bad.ok).toBe(false);
    if (!bad.ok) expect(bad.errors[0]).toMatch(/not valid JSON/);
    expect(parseGraphImport('[1,2]', knownTypes).ok).toBe(false);
    expect(parseGraphImport('"hi"', knownTypes).ok).toBe(false);
  });

  it('rejects oversized input without parsing it', () => {
    const r = parseGraphImport(' '.repeat(MAX_IMPORT_CHARS + 1) + good, knownTypes);
    expect(r.ok).toBe(false);
    if (!r.ok) expect(r.errors[0]).toMatch(/too large/);
  });

  it('rejects an unknown node type with a clear message', () => {
    const r = parseGraphImport(JSON.stringify({ startNodeId: 'a', nodes: [{ nodeId: 'a', nodeType: 'evil.exec', properties: {} }], edges: [] }), knownTypes);
    expect(r.ok).toBe(false);
    if (!r.ok) expect(r.errors.join(' ')).toMatch(/unknown type "evil.exec"/);
  });

  it('rejects structural problems: dangling edge, bad condition, missing start, duplicates, non-string properties', () => {
    const node = (id: string, extra: object = {}) => ({ nodeId: id, nodeType: 'terminal', properties: {}, ...extra });
    const cases: Array<[object, RegExp]> = [
      [{ startNodeId: 'zzz', nodes: [node('a')], edges: [] }, /does not match any node/],
      [{ startNodeId: 'a', nodes: [node('a'), node('a')], edges: [] }, /Duplicate node id/],
      [{ startNodeId: 'a', nodes: [node('a')], edges: [{ edgeId: 'e', fromNodeId: 'a', toNodeId: 'x', conditionType: 'Always' }] }, /does not exist/],
      [{ startNodeId: 'a', nodes: [node('a'), node('b')], edges: [{ edgeId: 'e', fromNodeId: 'a', toNodeId: 'b', conditionType: 'Sometimes' }] }, /unknown condition/],
      [{ startNodeId: 'a', nodes: [node('a', { properties: { K: 5 } })], edges: [] }, /must be a string/],
      [{ startNodeId: 'a', nodes: [], edges: [] }, /no nodes/],
      [{ startNodeId: 'a', nodes: 'x', edges: [] }, /"nodes" must be an array/],
    ];
    for (const [doc, pattern] of cases) {
      const r = parseGraphImport(JSON.stringify(doc), knownTypes);
      expect(r.ok, JSON.stringify(doc)).toBe(false);
      if (!r.ok) expect(r.errors.join(' ')).toMatch(pattern);
    }
  });

  it('refuses prototype-polluting keys and never pollutes Object.prototype', () => {
    const text = '{"startNodeId":"a","nodes":[{"nodeId":"a","nodeType":"terminal","properties":{"__proto__":"x"}}],"edges":[]}';
    const r = parseGraphImport(text, knownTypes);
    expect(r.ok).toBe(false);
    expect(({} as Record<string, unknown>)['x']).toBeUndefined();
  });

  it('ignores unknown extra top-level fields such as authorId and never keeps parsed objects by reference', () => {
    const r = parseGraphImport(JSON.stringify({ authorId: 'someone', startNodeId: 'a', nodes: [{ nodeId: 'a', nodeType: 'terminal', properties: {}, onclick: 'alert(1)' }], edges: [] }), knownTypes);
    expect(r.ok).toBe(true);
    if (r.ok) expect(Object.keys(r.graph.nodes[0]).sort()).toEqual(['displayName', 'nodeId', 'nodeType', 'properties']);
  });
});
