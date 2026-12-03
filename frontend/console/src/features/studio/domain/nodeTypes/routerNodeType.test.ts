// File: routerNodeType.test.ts
// Proves the Router node type's Studio validation agrees with the server's rules (RouterContract.Parse and RouterRules): the fallback is required and must name a drawn line,
// 2 to 50 lines, valid and unique names, descriptions, every normal connection carries a line, no line on an On error connection, the wait limit, and the agent pin (literal ids,
// published, fits the Classifier / Router shape). Messages and codes are the server's. Steps: build small graphs, run validate, read the codes.

import { describe, expect, it } from 'vitest';
import { GraphValidator } from '../validation/GraphValidator';
import type { GraphEdge, GraphNode, WorkflowGraph } from '../types';
import type { NodeValidationContext } from './INodeTypeDefinition';
import { buildNodeTypeRegistry } from './registry';
import { routerNodeType } from './routerNodeType';
import { ROUTER_ERROR_MESSAGES, parseRouterLines, routerErrorMessage } from './routerRules';

const AGENT = '11111111-1111-1111-1111-111111111111';
const VERSION = '22222222-2222-2222-2222-222222222222';
const lines = (...names: string[]) => JSON.stringify(names.map((n, i) => ({ edgeId: `e${i + 1}`, name: n, description: `${n} things` })));

/** A Router node with the given property overrides (valid by default: three lines, fallback other, a pinned version). */
function router(over: Record<string, string> = {}): GraphNode {
  return { nodeId: 'r', nodeType: 'agent.router', displayName: 'Route it', properties: { AgentId: AGENT, AgentVersionId: VERSION, Lines: lines('invoice', 'complaint', 'other'), FallbackLine: 'other', ...over } };
}
const edges = (...conditions: GraphEdge['conditionType'][]): GraphEdge[] => conditions.map((c, i) => ({ edgeId: `e${i + 1}`, fromNodeId: 'r', toNodeId: `t${i + 1}`, conditionType: c }));
const graphOf = (node: GraphNode, es: GraphEdge[]): WorkflowGraph => ({ startNodeId: 'r', nodes: [node], edges: es });
const codes = (node: GraphNode, es: GraphEdge[] = edges('Always', 'Always', 'Always'), context?: NodeValidationContext) => routerNodeType.validate(node, graphOf(node, es), context).map((i) => i.code);

describe('Router node type', () => {
  it('has no issue when lines, fallback, connections and pin are all right', () => {
    expect(codes(router())).toEqual([]);
  });

  it('requires the fallback: ROUTER_FALLBACK_MISSING, once, in the server words', () => {
    const issues = routerNodeType.validate(router({ FallbackLine: '' }), graphOf(router({ FallbackLine: '' }), edges('Always', 'Always', 'Always')));
    expect(issues.map((i) => i.code)).toEqual(['ROUTER_FALLBACK_MISSING']);
    expect(issues[0]!.message).toContain('A Router needs a fallback line: the line it takes when the agent cannot decide. Pick one of the lines.');
    expect(issues[0]!.severity).toBe('blocking');
  });

  it('refuses a fallback that is not a drawn line', () => {
    expect(codes(router({ FallbackLine: 'nope' }))).toEqual(['ROUTER_FALLBACK_UNKNOWN']);
  });

  it('needs at least two lines and at most fifty', () => {
    expect(codes(router({ Lines: lines('only'), FallbackLine: 'only' }), edges('Always'))).toEqual(['ROUTER_LINES_TOO_FEW']);
    const many = Array.from({ length: 51 }, (_, i) => `l${i}`);
    const found = parseRouterLines({ Lines: lines(...many), FallbackLine: 'l0' }).problems.map((p) => p.code);
    expect(found).toContain('ROUTER_LINES_TOO_MANY');
  });

  it('refuses a bad, repeated or undescribed line name', () => {
    expect(codes(router({ Lines: lines('bad name', 'b', 'c'), FallbackLine: 'c' }))).toContain('ROUTER_LINE_NAME_INVALID');
    expect(codes(router({ Lines: lines('a', 'a', 'c'), FallbackLine: 'c' }))).toContain('ROUTER_LINE_NAME_DUPLICATE');
    const noDescription = JSON.stringify([{ edgeId: 'e1', name: 'a', description: '' }, { edgeId: 'e2', name: 'b', description: 'x' }, { edgeId: 'e3', name: 'c', description: 'y' }]);
    expect(codes(router({ Lines: noDescription, FallbackLine: 'c' }))).toContain('ROUTER_LINE_DESCRIPTION_MISSING');
  });

  it('refuses a line name with a trailing newline, as the server does', () => {
    expect(codes(router({ Lines: lines('a\n', 'b', 'c'), FallbackLine: 'c' }))).toContain('ROUTER_LINE_NAME_INVALID');
  });

  it('refuses lines that are not valid JSON, with the server code', () => {
    expect(codes(router({ Lines: 'not json' }))).toContain('ROUTER_LINES_INVALID');
    expect(codes(router({ Lines: '' }))).toContain('ROUTER_LINES_INVALID');
  });

  it('a normal connection with no line is ROUTER_EDGE_WITHOUT_LINE; an On error connection needs none', () => {
    expect(codes(router(), edges('Always', 'Always', 'Always', 'Always'))).toEqual(['ROUTER_EDGE_WITHOUT_LINE']);
    expect(codes(router(), edges('Always', 'Always', 'Always', 'OnFailure'))).toEqual([]);
  });

  it('a line on a missing connection, or on an On error connection, is refused', () => {
    expect(codes(router(), edges('Always', 'Always'))).toEqual(['ROUTER_LINE_EDGE_MISSING']);
    expect(codes(router(), edges('Always', 'OnFailure', 'Always'))).toEqual(['ROUTER_LINE_ON_FAILURE_EDGE']);
  });

  it('checks the wait limit: whole number from 0 to 86400', () => {
    expect(codes(router({ TimeoutSeconds: '30' }))).toEqual([]);
    expect(codes(router({ TimeoutSeconds: '0' }))).toEqual([]);
    expect(codes(router({ TimeoutSeconds: '86401' }))).toEqual(['ROUTER_TIMEOUT_INVALID']);
    expect(codes(router({ TimeoutSeconds: '1.5' }))).toEqual(['ROUTER_TIMEOUT_INVALID']);
    expect(codes(router({ TimeoutSeconds: '-1' }))).toEqual(['ROUTER_TIMEOUT_INVALID']);
  });

  it('requires the pin and rejects a non-id pin (AGENT_PIN_INVALID)', () => {
    expect(codes(router({ AgentVersionId: '' }))).toEqual(['MISSING_REQUIRED_PROPERTY']);
    expect(codes(router({ AgentVersionId: '{{nodes.x.output.v}}' }))).toEqual(['AGENT_PIN_INVALID']);
  });

  it('uses the catalog answer: not found, not published, and an agent that does not fit', () => {
    const pins = (status: 'published' | 'draft' | 'not-found'): NodeValidationContext => ({ agentVersionPins: new Map([[VERSION, status]]) });
    expect(codes(router(), undefined, pins('not-found'))).toEqual(['AGENT_PIN_NOT_FOUND']);
    expect(codes(router(), undefined, pins('draft'))).toEqual(['AGENT_VERSION_NOT_PUBLISHED']);
    expect(codes(router(), undefined, pins('published'))).toEqual([]);

    const fitting = {
      inputSchemaJson: '{"type":"object","properties":{"item":{},"categories":{}},"required":["item","categories"]}',
      outputSchemaJson: '{"type":"object","properties":{"category":{},"reason":{},"confidence":{}},"required":["category","reason"]}',
    };
    expect(codes(router(), undefined, { agentContracts: new Map([[VERSION, fitting]]) })).toEqual([]);
    expect(codes(router(), undefined, { agentContracts: new Map([[VERSION, { inputSchemaJson: null, outputSchemaJson: null }]]) })).toEqual(['ROUTER_AGENT_UNFIT']);
    const extraRequired = { ...fitting, inputSchemaJson: '{"type":"object","properties":{"item":{},"categories":{}},"required":["item","categories","tone"]}' };
    expect(codes(router(), undefined, { agentContracts: new Map([[VERSION, extraRequired]]) })).toEqual(['ROUTER_AGENT_UNFIT']);
  });

  it('is registered next to Decision in the Logic group and carries no retry keys', () => {
    const registry = buildNodeTypeRegistry([]);
    const keys = [...registry.keys()];
    expect(keys.indexOf('agent.router')).toBe(keys.indexOf('decision') + 1);
    expect(registry.get('agent.router')!.displayName).toBe('Router');
    expect(Object.keys(routerNodeType.getPropertySchema())).not.toContain('MaxAttempts');
  });

  it('every server error code has a friendly sentence', () => {
    for (const code of ['ROUTER_FALLBACK_MISSING', 'ROUTER_FALLBACK_UNKNOWN', 'ROUTER_LINES_INVALID', 'ROUTER_LINES_TOO_FEW', 'ROUTER_LINES_TOO_MANY', 'ROUTER_LINE_NAME_INVALID', 'ROUTER_LINE_NAME_DUPLICATE', 'ROUTER_LINE_DESCRIPTION_MISSING', 'ROUTER_LINE_EDGE_MISSING', 'ROUTER_EDGE_WITHOUT_LINE', 'ROUTER_LINE_ON_FAILURE_EDGE', 'ROUTER_TIMEOUT_INVALID', 'ROUTER_AGENT_UNFIT', 'AGENT_PIN_INVALID', 'AGENT_PIN_NOT_FOUND', 'AGENT_VERSION_NOT_PUBLISHED', 'AGENT_ARCHIVED']) {
      expect(routerErrorMessage(code), code).toBeTruthy();
    }
    expect(routerErrorMessage('SOMETHING_ELSE')).toBeUndefined();
    expect(Object.keys(ROUTER_ERROR_MESSAGES)).toHaveLength(17);
  });

  it('the graph validator blocks a Router without a fallback', () => {
    const node = router({ FallbackLine: '' });
    const end: GraphNode = { nodeId: 't1', nodeType: 'terminal', properties: { Outcome: 'Succeeded' } };
    const graph: WorkflowGraph = { startNodeId: 'r', nodes: [node, end, { ...end, nodeId: 't2' }, { ...end, nodeId: 't3' }], edges: edges('Always', 'Always', 'Always') };
    const found = new GraphValidator(buildNodeTypeRegistry([])).validate(graph).filter((i) => i.nodeId === 'r');
    expect(found.map((i) => i.code)).toEqual(['ROUTER_FALLBACK_MISSING']);
  });
});
