// File: contractWarnings.test.ts
// Tests for the two agent-contract warnings (build-agent-contracts) and their wiring into GraphValidator: the type-mismatch
// warning (known source type versus the input schema, integer and number compatible, unknown never reported, literals and
// $optional wrappers included) and the needs_review-unhandled warning (handled and unhandled cases, never blocking, only
// for a version known to declare an output schema).

import { describe, expect, it } from 'vitest';
import type { AgentContract } from '../nodeTypes/INodeTypeDefinition';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { GraphNode, WorkflowGraph } from '../types';
import { GraphValidator } from './GraphValidator';
import { needsReviewWarnings, typeMismatchWarnings } from './contractWarnings';

const AGENT = '11111111-1111-1111-1111-111111111111';
const V_EXTRACT = '22222222-2222-2222-2222-222222222221';
const V_VALIDATE = '22222222-2222-2222-2222-222222222222';
const V_PLAIN = '22222222-2222-2222-2222-222222222223';

const EXTRACT_OUT = JSON.stringify({ type: 'object', properties: { vendorName: { type: 'string' }, total: { type: 'number' }, count: { type: 'integer' } } });
const VALIDATE_IN = JSON.stringify({ type: 'object', required: ['vendor', 'total'], properties: { vendor: { type: 'string' }, total: { type: 'number' }, lineCount: { type: 'integer' }, flag: { type: 'boolean' } } });

const contracts = new Map<string, AgentContract>([
  [V_EXTRACT, { inputSchemaJson: null, outputSchemaJson: EXTRACT_OUT }],
  [V_VALIDATE, { inputSchemaJson: VALIDATE_IN, outputSchemaJson: JSON.stringify({ type: 'object', properties: { verdict: { type: 'string' } } }) }],
  [V_PLAIN, { inputSchemaJson: null, outputSchemaJson: null }],
]);

/** A graph extract -> validate -> end, with the given validate InputBindings. */
function graphWith(inputBindings: string, extra: GraphNode[] = [], edges: WorkflowGraph['edges'] = []): WorkflowGraph {
  return {
    startNodeId: 'extract',
    nodes: [
      { nodeId: 'extract', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_EXTRACT } },
      { nodeId: 'validate', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_VALIDATE, InputBindings: inputBindings } },
      ...extra,
    ],
    edges: [{ edgeId: 'e1', fromNodeId: 'extract', toNodeId: 'validate', conditionType: 'Always' }, ...edges],
  };
}

describe('typeMismatchWarnings', () => {
  it('warns when a known source type cannot fit the field', () => {
    const issues = typeMismatchWarnings(graphWith(JSON.stringify({ vendor: '{{nodes.extract.output.result.total}}', total: '{{nodes.extract.output.result.total}}' })), contracts);
    expect(issues).toHaveLength(1);
    expect(issues[0]).toMatchObject({ severity: 'warning', code: 'BINDING_TYPE_MISMATCH', nodeId: 'validate' });
    expect(issues[0].message).toContain('"vendor" expects string');
    expect(issues[0].message).toContain('is number');
  });

  it('treats integer and number as compatible both ways', () => {
    const issues = typeMismatchWarnings(graphWith(JSON.stringify({ vendor: 'x', total: '{{nodes.extract.output.result.count}}', lineCount: '{{nodes.extract.output.result.total}}' })), contracts);
    expect(issues).toEqual([]);
  });

  it('never reports an unknown source: workflow input, assets, a missing path, a version that is not loaded', () => {
    const bindings = JSON.stringify({ vendor: '{{input.vendor}}', total: '{{assets.Limit}}', lineCount: '{{nodes.extract.output.result.nothing}}', flag: '{{nodes.extract.output.result.vendorName}}' });
    expect(typeMismatchWarnings(graphWith(bindings), contracts).map((i) => i.message).join(' ')).toContain('"flag" expects boolean');
    expect(typeMismatchWarnings(graphWith(JSON.stringify({ vendor: '{{input.vendor}}', total: '{{assets.Limit}}', lineCount: '{{nodes.extract.output.result.nothing}}' })), contracts)).toEqual([]);
    expect(typeMismatchWarnings(graphWith(JSON.stringify({ total: '{{nodes.extract.output.result.vendorName}}' })), new Map([[V_VALIDATE, contracts.get(V_VALIDATE)!]]))).toEqual([]);
    expect(typeMismatchWarnings(graphWith(JSON.stringify({ total: '{{nodes.extract.output.result.vendorName}}' })), undefined)).toEqual([]);
  });

  it('checks literals (a number literal for a text field, text for a number field) and sees through $optional', () => {
    const issues = typeMismatchWarnings(graphWith(JSON.stringify({ vendor: 5, total: 'abc', lineCount: { $optional: '{{nodes.extract.output.result.vendorName}}' } })), contracts);
    expect(issues.map((i) => i.message.match(/input "(\w+)"/)![1])).toEqual(['vendor', 'total', 'lineCount']);
  });

  it('ignores fields the schema does not declare, bindings that are not JSON, and agents with no input schema', () => {
    expect(typeMismatchWarnings(graphWith(JSON.stringify({ unknown: 5 })), contracts)).toEqual([]);
    expect(typeMismatchWarnings(graphWith('{not json'), contracts)).toEqual([]);
    expect(typeMismatchWarnings(graphWith(''), contracts)).toEqual([]);
  });
});

describe('needsReviewWarnings', () => {
  it('warns, naming the node, when nothing after a typed agent branches on its status', () => {
    const issues = needsReviewWarnings(graphWith('{}'), contracts);
    expect(issues.map((i) => i.nodeId)).toEqual(['extract', 'validate']);
    expect(issues[0]).toMatchObject({ severity: 'warning', code: 'AGENT_NEEDS_REVIEW_UNHANDLED' });
    expect(issues[0].message).toContain('needs_review is not handled');
    expect(issues[0].message).toContain('"extract"');
  });

  it('is satisfied by a Decision after the agent whose Field is that agent\'s output.status', () => {
    const decision: GraphNode = { nodeId: 'review', nodeType: 'decision', properties: { Field: '{{nodes.extract.output.status}}', Operator: 'Equals', ExpectedValue: 'needs_review' } };
    const graph = graphWith('{}', [decision], [{ edgeId: 'e2', fromNodeId: 'extract', toNodeId: 'review', conditionType: 'Always' }]);
    const handled = needsReviewWarnings(graph, contracts).map((i) => i.nodeId);
    expect(handled).not.toContain('extract');
    expect(handled).toContain('validate');
  });

  it('is not satisfied by a Decision on another field, another node\'s status, or one the agent cannot reach', () => {
    const onOtherField: GraphNode = { nodeId: 'd1', nodeType: 'decision', properties: { Field: '{{nodes.extract.output.result.total}}', Operator: 'Equals', ExpectedValue: '1' } };
    const onOtherNode: GraphNode = { nodeId: 'd2', nodeType: 'decision', properties: { Field: '{{nodes.validate.output.status}}', Operator: 'Equals', ExpectedValue: 'x' } };
    const graph = graphWith('{}', [onOtherField, onOtherNode], [
      { edgeId: 'e2', fromNodeId: 'extract', toNodeId: 'd1', conditionType: 'Always' },
      { edgeId: 'e3', fromNodeId: 'validate', toNodeId: 'd2', conditionType: 'Always' },
    ]);
    expect(needsReviewWarnings(graph, contracts).map((i) => i.nodeId)).toContain('extract');
    const unreachable: GraphNode = { nodeId: 'd3', nodeType: 'decision', properties: { Field: '{{nodes.extract.output.status}}', Operator: 'Equals', ExpectedValue: 'x' } };
    expect(needsReviewWarnings(graphWith('{}', [unreachable]), contracts).map((i) => i.nodeId)).toContain('extract');
  });

  it('does not warn for an agent known to have no output schema, an unloaded version or an unpinned node', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'a',
      nodes: [
        { nodeId: 'a', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_PLAIN } },
        { nodeId: 'b', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: '99999999-9999-9999-9999-999999999999' } },
        { nodeId: 'c', nodeType: 'agent.invoke', properties: {} },
      ],
      edges: [],
    };
    expect(needsReviewWarnings(graph, contracts)).toEqual([]);
    expect(needsReviewWarnings(graphWith('{}'), undefined)).toEqual([]);
  });
});

describe('GraphValidator wiring', () => {
  const registry = buildNodeTypeRegistry(['HttpApi']);
  const withEnd = (graph: WorkflowGraph): WorkflowGraph => ({
    ...graph,
    nodes: [...graph.nodes, { nodeId: 'end', nodeType: 'terminal', properties: {} }],
    edges: [...graph.edges, { edgeId: 'eEnd', fromNodeId: 'validate', toNodeId: 'end', conditionType: 'Always' }],
  });

  it('adds both warnings when contracts are supplied, and none of them blocks', () => {
    const graph = withEnd(graphWith(JSON.stringify({ vendor: '{{nodes.extract.output.result.total}}', total: '{{nodes.extract.output.result.total}}' })));
    const issues = new GraphValidator(registry, { agentContracts: contracts }).validate(graph);
    const codes = issues.map((i) => i.code);
    expect(codes).toContain('BINDING_TYPE_MISMATCH');
    expect(codes).toContain('AGENT_NEEDS_REVIEW_UNHANDLED');
    expect(issues.filter((i) => i.severity === 'blocking')).toEqual([]);
  });

  it('adds nothing when no contracts are supplied', () => {
    const graph = withEnd(graphWith(JSON.stringify({ vendor: '{{nodes.extract.output.result.total}}', total: 1 })));
    const codes = new GraphValidator(registry).validate(graph).map((i) => i.code);
    expect(codes).not.toContain('BINDING_TYPE_MISMATCH');
    expect(codes).not.toContain('AGENT_NEEDS_REVIEW_UNHANDLED');
  });

  it('reports a malformed InputBindings and a malformed Mapping as blocking', () => {
    const graph: WorkflowGraph = {
      startNodeId: 'validate',
      nodes: [
        { nodeId: 'validate', nodeType: 'agent.invoke', properties: { AgentId: AGENT, AgentVersionId: V_VALIDATE, InputBindings: '[1]' } },
        { nodeId: 'map', nodeType: 'data.transform', properties: { Mapping: '{oops', OutputSchemaJson: '[1]' } },
        { nodeId: 'end', nodeType: 'terminal', properties: {} },
      ],
      edges: [
        { edgeId: 'e1', fromNodeId: 'validate', toNodeId: 'map', conditionType: 'Always' },
        { edgeId: 'e2', fromNodeId: 'map', toNodeId: 'end', conditionType: 'Always' },
      ],
    };
    const blocking = new GraphValidator(registry).validate(graph).filter((i) => i.severity === 'blocking').map((i) => i.code);
    expect(blocking).toEqual(expect.arrayContaining(['AGENT_INPUT_BINDINGS_INVALID', 'TRANSFORM_MAPPING_INVALID', 'TRANSFORM_OUTPUT_SCHEMA_INVALID']));
  });
});
