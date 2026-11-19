// File: agentContracts.test.ts
// Unit tests for the typed-binding knowledge (build-agent-contracts): the envelope schema, the paths offered for an agent
// step with and without an output schema and for a Map Data node with an output schema, the type at a binding's source, the
// input properties of a version, the typed picker data from computeAvailableBindings, and the unknown-stays-unknown rule.

import { describe, expect, it } from 'vitest';
import type { AgentContract } from '../nodeTypes/INodeTypeDefinition';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../types';
import { contractOf, envelopeSchema, inputPropertiesOf, listOutputPaths, outputSchemaOf, sourceTypeOf } from './agentContracts';
import { computeAvailableBindings } from './bindingScope';
import { parseBindingTemplate } from './bindingSyntax';

const AGENT = '11111111-1111-1111-1111-111111111111';
const V_TYPED = '22222222-2222-2222-2222-222222222221';
const V_PLAIN = '22222222-2222-2222-2222-222222222222';

const OUTPUT = JSON.stringify({
  type: 'object',
  required: ['vendorName', 'total'],
  properties: { vendorName: { type: 'string' }, total: { type: 'number' }, lines: { type: 'array', items: { type: 'object', properties: { amount: { type: 'number' } } } } },
});
const INPUT = JSON.stringify({ type: 'object', required: ['vendor'], properties: { vendor: { type: 'string', description: 'Vendor name' }, total: { type: 'number' }, currency: { type: 'string', enum: ['USD', 'EUR'] } } });

const contracts = new Map<string, AgentContract>([
  [V_TYPED, { inputSchemaJson: INPUT, outputSchemaJson: OUTPUT }],
  [V_PLAIN, { inputSchemaJson: null, outputSchemaJson: null }],
]);

const agent = (nodeId: string, version: string): GraphNode => ({ nodeId, nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: version } });

describe('envelopeSchema', () => {
  it('puts the output schema under result, and offers text only for a schema-less agent', () => {
    const typed = envelopeSchema({ type: 'object', properties: { x: { type: 'string' } } }) as { properties: Record<string, unknown> };
    expect(Object.keys(typed.properties)).toEqual(expect.arrayContaining(['status', 'result', 'summary', 'artifacts', 'confidence']));
    expect(typed.properties['text']).toBeUndefined();
    const plain = envelopeSchema(null) as { properties: Record<string, unknown> };
    expect(plain.properties['text']).toEqual({ type: 'string' });
  });
});

describe('listOutputPaths', () => {
  it('offers status, summary, confidence, artifacts[0].ref and result fields (nested and list items) for a typed agent, and no text', () => {
    const paths = listOutputPaths(agent('extract', V_TYPED), contracts)!.map((p) => p.path);
    expect(paths).toEqual(expect.arrayContaining(['status', 'summary', 'confidence', 'artifacts[0].ref', 'result.vendorName', 'result.total', 'result.lines[0].amount']));
    expect(paths).not.toContain('text');
    expect(paths).not.toContain('turnText');
    expect(paths.some((p) => p.startsWith('evidence[0]') || p.startsWith('issues[0]'))).toBe(false);
  });

  it('marks required result fields and gives the status its type', () => {
    const byPath = new Map(listOutputPaths(agent('extract', V_TYPED), contracts)!.map((p) => [p.path, p]));
    expect(byPath.get('result.total')).toMatchObject({ type: 'number', required: true });
    expect(byPath.get('result.lines')).toMatchObject({ type: 'array' });
    expect(byPath.get('status')).toMatchObject({ type: 'string', enumValues: ['succeeded', 'needs_review', 'failed'] });
  });

  it('offers text and the envelope fields only for a schema-less agent', () => {
    const paths = listOutputPaths(agent('chat', V_PLAIN), contracts)!.map((p) => p.path);
    expect(paths).toContain('text');
    expect(paths).toContain('status');
    expect(paths).toContain('result.text');
  });

  it('is unknown (undefined) when the version is not loaded or the output schema does not parse', () => {
    expect(listOutputPaths(agent('x', '99999999-9999-9999-9999-999999999999'), contracts)).toBeUndefined();
    expect(listOutputPaths(agent('x', V_TYPED), new Map([[V_TYPED, { inputSchemaJson: null, outputSchemaJson: '{bad' }]]))).toBeUndefined();
    expect(listOutputPaths(agent('x', V_TYPED), undefined)).toBeUndefined();
  });

  it('lists the declared output schema fields of a Map Data node', () => {
    const node: GraphNode = {
      nodeId: 'map',
      nodeType: 'data.transform',
      properties: { Mapping: '{}', OutputSchemaJson: JSON.stringify({ type: 'object', properties: { subject: { type: 'object', properties: { total: { type: 'number' } } }, rules: { type: 'array', items: { type: 'string' } } } }) },
    };
    expect(listOutputPaths(node, contracts)!.map((p) => p.path)).toEqual(['subject', 'subject.total', 'rules', 'rules[0]']);
  });

  it('is unknown for a Map Data node without an output schema and for other node types', () => {
    expect(listOutputPaths({ nodeId: 'm', nodeType: 'data.transform', properties: { Mapping: '{}' } }, contracts)).toBeUndefined();
    expect(listOutputPaths({ nodeId: 'h', nodeType: 'toolkit.http', properties: {} }, contracts)).toBeUndefined();
  });
});

describe('contractOf and outputSchemaOf', () => {
  it('finds the pinned version case-insensitively and ignores unpinned or non-agent nodes', () => {
    expect(contractOf({ nodeId: 'a', nodeType: 'agent.invoke', properties: { AgentVersionId: V_TYPED.toUpperCase() } }, contracts)?.outputSchemaJson).toBe(OUTPUT);
    expect(contractOf({ nodeId: 'a', nodeType: 'agent.invoke', properties: {} }, contracts)).toBeUndefined();
    expect(contractOf({ nodeId: 'a', nodeType: 'decision', properties: { AgentVersionId: V_TYPED } }, contracts)).toBeUndefined();
    expect(outputSchemaOf(agent('a', V_TYPED), contracts)).toBeDefined();
  });
});

describe('sourceTypeOf', () => {
  const graph: WorkflowGraph = { startNodeId: 'extract', nodes: [agent('extract', V_TYPED), agent('chat', V_PLAIN), { nodeId: 'web', nodeType: 'toolkit.http', properties: {} }], edges: [] };

  /** Parses one binding's text into its reference. */
  function ref(text: string) {
    const parsed = parseBindingTemplate(text);
    if (!parsed.ok || !('reference' in parsed.segments[0])) throw new Error('bad reference in test');
    return parsed.segments[0].reference;
  }

  it('knows envelope and result types of an upstream typed agent', () => {
    expect(sourceTypeOf(graph, ref('{{nodes.extract.output.result.total}}'), contracts)).toBe('number');
    expect(sourceTypeOf(graph, ref('{{nodes.extract.output.status}}'), contracts)).toBe('string');
    expect(sourceTypeOf(graph, ref('{{nodes.extract.output.result.lines[0].amount}}'), contracts)).toBe('number');
    expect(sourceTypeOf(graph, ref('{{nodes.extract.output.artifacts[0].ref}}'), contracts)).toBe('string');
    expect(sourceTypeOf(graph, ref('{{nodes.extract.output.confidence}}'), contracts)).toBe('number');
    expect(sourceTypeOf(graph, ref('{{nodes.chat.output.text}}'), contracts)).toBe('string');
  });

  it('is unknown for workflow input, assets, other node types and paths the schema does not describe', () => {
    expect(sourceTypeOf(graph, ref('{{input.amount}}'), contracts)).toBeUndefined();
    expect(sourceTypeOf(graph, ref('{{assets.Base}}'), contracts)).toBeUndefined();
    expect(sourceTypeOf(graph, ref('{{nodes.web.output.body}}'), contracts)).toBeUndefined();
    expect(sourceTypeOf(graph, ref('{{nodes.extract.output.result.nothing}}'), contracts)).toBeUndefined();
    expect(sourceTypeOf(graph, ref('{{nodes.extract.output.result.total}}'), undefined)).toBeUndefined();
  });
});

describe('inputPropertiesOf', () => {
  it('lists the properties with type, required flag, description and enum', () => {
    const props = inputPropertiesOf(INPUT)!;
    expect(props.map((p) => p.name)).toEqual(['vendor', 'total', 'currency']);
    expect(props[0]).toMatchObject({ type: 'string', required: true, description: 'Vendor name' });
    expect(props[1]).toMatchObject({ type: 'number', required: false });
    expect(props[2].enumValues).toEqual(['USD', 'EUR']);
  });

  it('is null when there is no usable schema', () => {
    expect(inputPropertiesOf(null)).toBeNull();
    expect(inputPropertiesOf('')).toBeNull();
    expect(inputPropertiesOf('{bad')).toBeNull();
  });
});

describe('typed paths reach the binding picker data', () => {
  const registry = buildNodeTypeRegistry(['HttpApi']);
  const graph: WorkflowGraph = {
    startNodeId: 'extract',
    nodes: [agent('extract', V_TYPED), agent('chat', V_PLAIN), { nodeId: 'web', nodeType: 'toolkit.http', properties: {} }, { nodeId: 'next', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_TYPED } }],
    edges: [
      { edgeId: 'e1', fromNodeId: 'extract', toNodeId: 'chat', conditionType: 'Always' },
      { edgeId: 'e2', fromNodeId: 'chat', toNodeId: 'web', conditionType: 'Always' },
      { edgeId: 'e3', fromNodeId: 'web', toNodeId: 'next', conditionType: 'Always' },
    ],
  };

  it('gives typed paths to agent sources and the flat fields to others', () => {
    const sources = computeAvailableBindings(graph, 'next', registry, contracts).nodes;
    expect(sources.find((s) => s.nodeId === 'extract')?.paths?.map((p) => p.path)).toContain('result.total');
    expect(sources.find((s) => s.nodeId === 'chat')?.paths?.map((p) => p.path)).toContain('text');
    const web = sources.find((s) => s.nodeId === 'web');
    expect(web?.paths).toBeUndefined();
  });

  it('without contracts every source falls back to the documented fields (including the envelope ones for an agent)', () => {
    const sources = computeAvailableBindings(graph, 'next', registry).nodes;
    expect(sources.every((s) => s.paths === undefined)).toBe(true);
    expect(sources.find((s) => s.nodeId === 'extract')?.fields.map((f) => f.key)).toEqual(expect.arrayContaining(['status', 'result', 'summary', 'artifacts', 'confidence', 'text']));
  });
});
