/**
 * File: dataMapping.test.ts
 * Pins the Studio half of the data-flow contract: the binding parser (mirror of the Agent Runner's
 * BindingTemplate), the reachability rule that decides what the picker offers and the validator
 * accepts, graph-level binding validation through the real GraphValidator, the transform node, and
 * the dry-run's mocked binding view. Uses the REAL node type registry so output field names stay
 * honest to what the node types really declare.
 */
import { describe, expect, it } from 'vitest';
import { buildNodeTypeRegistry } from '../nodeTypes/registry';
import type { GraphEdge, GraphNode, WorkflowGraph } from '../types';
import { GraphSimulator } from '../simulation/GraphSimulator';
import { GraphValidator } from '../validation/GraphValidator';
import { computeAvailableBindings } from './bindingScope';
import { findBindingReferences, isSingleReference, parseBindingTemplate } from './bindingSyntax';
import { parseTransformFields } from './transformFields';

const registry = buildNodeTypeRegistry(['HttpApi']);

const node = (nodeId: string, nodeType: string, properties: Record<string, string> = {}): GraphNode => ({ nodeId, nodeType, properties });
const edge = (from: string, to: string, conditionType: GraphEdge['conditionType'] = 'Always'): GraphEdge => ({
  edgeId: `${from}->${to}:${conditionType}`,
  fromNodeId: from,
  toNodeId: to,
  conditionType,
});
const graph = (nodes: GraphNode[], edges: GraphEdge[], startNodeId = nodes[0].nodeId): WorkflowGraph => ({ startNodeId, nodes, edges });
const codes = (g: WorkflowGraph) => new GraphValidator(registry).validate(g).map((i) => i.code);

describe('binding syntax', () => {
  it.each([
    ['{{input.amount}}', 'input', undefined],
    ['{{ nodes.fetch_xe.output.body }}', 'node', 'fetch_xe'],
    ['{{nodes.a-b.output}}', 'node', 'a-b'],
    ['{{assets.ApiBaseUrl}}', 'asset', 'ApiBaseUrl'],
    ['{{item.sku}}', 'item', undefined],
    ['{{index}}', 'index', undefined],
    ['{{count}}', 'count', undefined],
  ])('parses %s', (text, root, id) => {
    const result = parseBindingTemplate(text);
    expect(result.ok).toBe(true);
    const [reference] = findBindingReferences(text);
    expect(reference.root).toBe(root);
    expect(reference.id).toBe(id);
    expect(isSingleReference(text)).toBe(true);
  });

  it.each([
    '{{input.a + 1}}',
    '{{input.a; DROP TABLE x}}',
    '{{input.a | upper}}',
    "{{eval('1')}}",
    "{{constructor.constructor('x')()}}",
    '{{__proto__.x}}',
    "{{input.'a'}}",
    '{{nodes.x.state}}',
    '{{nodes..output}}',
    '{{assets.}}',
    '{{index.x}}',
    '{{}}',
    '{{input.a',
    '{{input[abc]}}',
    '{{input[-1]}}',
  ])('rejects injection-shaped or malformed %s', (text) => {
    const result = parseBindingTemplate(text);
    expect(result.ok).toBe(false);
  });

  it('treats escaped braces and brace-free text as literal', () => {
    expect(parseBindingTemplate('a \\{{b}} c')).toEqual({ ok: true, segments: [{ literal: 'a {{b}} c' }] });
    expect(findBindingReferences('{"a":{"b":1}}')).toEqual([]);
  });

  it('enforces the same size limits as the runner', () => {
    expect(parseBindingTemplate('x'.repeat(16_385)).ok).toBe(false);
    expect(parseBindingTemplate('{{index}}'.repeat(65)).ok).toBe(false);
  });

  it('parses transform Fields lines and rejects malformed ones', () => {
    expect(parseTransformFields('# c\na = {{input.x}}\n\nb = text').fields.map((f) => f.name)).toEqual(['a', 'b']);
    expect(parseTransformFields('no equals').error).toMatch(/name = value/);
    expect(parseTransformFields('a = 1\na = 2').error).toMatch(/more than once/);
    expect(parseTransformFields('1a = 1').error).not.toBeNull();
  });
});

describe('what a node may reference (picker reachability)', () => {
  // start -> fetch -> fork -> (b1 | b2) -> join -> post -> end ; a stray node that nothing leads to
  const forkGraph = graph(
    [
      node('start', 'terminal'),
      node('fetch', 'toolkit.http', { Url: 'https://x' }),
      node('fork', 'parallel.fork'),
      node('b1', 'toolkit.http', { Url: 'https://x' }),
      node('b2', 'toolkit.http', { Url: 'https://x' }),
      node('join', 'parallel.join'),
      node('post', 'toolkit.http', { Url: 'https://x' }),
      node('end', 'terminal'),
      node('orphan', 'toolkit.http', { Url: 'https://x' }),
    ],
    [edge('start', 'fetch'), edge('fetch', 'fork'), edge('fork', 'b1'), edge('fork', 'b2'), edge('b1', 'join'), edge('b2', 'join'), edge('join', 'post'), edge('post', 'end')],
  );

  it('lists only nodes that can reach the node, with the exact runtime field names', () => {
    const forPost = computeAvailableBindings(forkGraph, 'post', registry).nodes.map((n) => n.nodeId);
    expect(forPost).toEqual(expect.arrayContaining(['fetch', 'fork', 'b1', 'b2', 'join']));
    expect(forPost).not.toContain('orphan');
    expect(forPost).not.toContain('post');
    expect(forPost).not.toContain('end');

    const fetchFields = computeAvailableBindings(forkGraph, 'post', registry).nodes.find((n) => n.nodeId === 'fetch')!.fields.map((f) => f.key);
    expect(fetchFields).toEqual(['statusCode', 'body']);
  });

  it('does not offer a sibling parallel branch to the other branch', () => {
    const forB1 = computeAvailableBindings(forkGraph, 'b1', registry).nodes.map((n) => n.nodeId);
    expect(forB1).toContain('fetch');
    expect(forB1).not.toContain('b2');
    expect(forB1).not.toContain('join');
  });

  it('offers item/index/count only inside a for-each body', () => {
    const loopGraph = graph(
      [node('start', 'terminal'), node('loop', 'loop.foreach', { Path: 'orders' }), node('call', 'toolkit.http', { Url: 'https://x' }), node('end', 'terminal')],
      [edge('start', 'loop'), edge('loop', 'call', 'OnSuccess'), edge('call', 'loop', 'OnSuccess'), edge('loop', 'end')],
    );
    expect(computeAvailableBindings(loopGraph, 'call', registry).inLoop).toBe(true);
    expect(computeAvailableBindings(loopGraph, 'end', registry).inLoop).toBe(false);
    expect(computeAvailableBindings(loopGraph, 'loop', registry).inLoop).toBe(false);
  });

  it('describes a transform node by the fields it sets', () => {
    const g = graph(
      [node('start', 'terminal'), node('shape', 'transform.set', { Fields: 'rate = {{input.r}}\nlabel = x' }), node('use', 'toolkit.http', { Url: 'https://x' })],
      [edge('start', 'shape'), edge('shape', 'use')],
    );
    expect(computeAvailableBindings(g, 'use', registry).nodes.find((n) => n.nodeId === 'shape')!.fields.map((f) => f.key)).toEqual(['rate', 'label']);
  });
});

describe('binding validation through GraphValidator', () => {
  const base = (url: string, extra: GraphNode[] = [], edges: GraphEdge[] = []) =>
    graph(
      [node('start', 'terminal'), node('fetch', 'toolkit.http', { Url: 'https://x' }), node('use', 'toolkit.http', { Url: url }), node('end', 'terminal'), ...extra],
      [edge('start', 'fetch'), edge('fetch', 'use'), edge('use', 'end'), ...edges],
    );

  it('accepts a valid binding and a graph with no bindings (no new issues)', () => {
    expect(codes(base('{{nodes.fetch.output.body}}'))).toEqual([]);
    expect(codes(base('{{nodes.fetch.output.Body.rate}}'))).toEqual([]); // case-tolerant + deeper path
    expect(codes(base('https://plain'))).toEqual([]);
  });

  it('flags syntax errors, unknown nodes, unreachable nodes, self references and unknown fields', () => {
    expect(codes(base('{{input.a + 1}}'))).toContain('BINDING_SYNTAX');
    expect(codes(base('{{nodes.ghost.output.body}}'))).toContain('BINDING_UNKNOWN_NODE');
    expect(codes(base('{{nodes.use.output.body}}'))).toContain('BINDING_SELF_REFERENCE');
    expect(codes(base('{{nodes.fetch.output.nope}}'))).toContain('BINDING_UNKNOWN_FIELD');

    // "later" sits after "use": it cannot have run before it.
    const later = base('{{nodes.later.output.body}}', [node('later', 'toolkit.http', { Url: 'https://x' })], [edge('use', 'later', 'OnFailure')]);
    expect(codes(later)).toContain('BINDING_NODE_NOT_UPSTREAM');
  });

  it('flags item/index/count outside a for-each body', () => {
    expect(codes(base('https://x/{{item.sku}}'))).toContain('BINDING_ITEM_OUTSIDE_LOOP');
  });

  it('flags a decision Field that is not exactly one binding', () => {
    const g = graph(
      [
        node('start', 'terminal'),
        node('fetch', 'toolkit.http', { Url: 'https://x' }),
        node('dec', 'decision', { Field: 'x{{nodes.fetch.output.statusCode}}', Operator: 'Equals', ExpectedValue: '200' }),
        node('end', 'terminal'),
      ],
      [edge('start', 'fetch'), edge('fetch', 'dec'), edge('dec', 'end', 'OnSuccess'), edge('dec', 'end', 'OnFailure')],
    );
    expect(codes(g)).toContain('BINDING_DECISION_FIELD_SHAPE');
    const ok = { ...g, nodes: g.nodes.map((n) => (n.nodeId === 'dec' ? { ...n, properties: { ...n.properties, Field: '{{nodes.fetch.output.statusCode}}' } } : n)) };
    expect(codes(ok)).not.toContain('BINDING_DECISION_FIELD_SHAPE');
  });

  it('only warns (never blocks) for braces in a property that does not support bindings', () => {
    const g = graph(
      [node('start', 'terminal'), node('think', 'harness.turn', { SystemInstructions: 'Reply as {{json}}' }), node('end', 'terminal')],
      [edge('start', 'think'), edge('think', 'end')],
    );
    const issues = new GraphValidator(registry).validate(g).filter((i) => i.code === 'BINDING_NOT_SUPPORTED');
    expect(issues).toHaveLength(1);
    expect(issues[0].severity).toBe('warning');
  });

  it('validates the transform node itself', () => {
    const bad = graph([node('start', 'terminal'), node('shape', 'transform.set', { Fields: 'oops' }), node('end', 'terminal')], [edge('start', 'shape'), edge('shape', 'end')]);
    expect(codes(bad)).toContain('TRANSFORM_FIELDS_INVALID');
  });

  it('every bindable property is an input-role property (the runner resolves nothing else)', () => {
    for (const definition of registry.values()) {
      for (const [key, property] of Object.entries(definition.getPropertySchema())) {
        if (property.bindable) {
          expect(property.role, `${definition.typeId}.${key}`).toBe('input');
        }
      }
    }
    const bindable = [...registry.values()].flatMap((d) => Object.entries(d.getPropertySchema()).filter(([, p]) => p.bindable).map(([k]) => `${d.typeId}.${k}`));
    // Must equal NodeBindings.BindableKeys in the Agent Runner (Application/Bindings/NodeBindings.cs).
    expect(bindable.sort()).toEqual(
      ['agent.invoke.TaskInput', 'agent.invoke.InputBindings', 'data.transform.Mapping', 'decision.Field', 'decision.CompareWithBinding', 'agent.router.TaskInput', 'transform.calculate.Values', 'file.read_table.ArtifactId', 'harness.turn.TaskInput', 'notify.webhook.Message', 'notify.webhook.Title', 'toolkit.http.Body', 'tool.run.Arguments', 'toolkit.http.Url', 'transform.set.Fields', 'queue.add_item.Content', 'queue.add_item.Reference', 'queue.add_item.BatchId', 'queue.add_item.Rows', 'queue.add_item.ReportingFields', 'queue.read_items.BatchId', 'queue.read_items.CreatedFrom', 'queue.read_items.CreatedTo', 'email.send.To', 'email.send.Cc', 'email.send.Bcc', 'email.send.ReplyTo', 'email.send.Subject', 'email.send.Body', 'email.send.Attachment', 'terminal.Result', 'terminal.ErrorMessage', 'terminal.ReportingFields'].sort(),
    );
  });
});

describe('dry-run simulation of bindings', () => {
  it('shows bound properties with labelled mock placeholders, and flags unresolvable ones', () => {
    const g = graph(
      [
        node('start', 'terminal'),
        node('fetch', 'toolkit.http', { Url: 'https://x/{{input.path}}' }),
        node('use', 'toolkit.http', { Url: 'https://x/{{nodes.fetch.output.body}}', Body: '{{nodes.ghost.output.x}}' }),
        node('end', 'terminal'),
      ],
      [edge('start', 'fetch'), edge('fetch', 'use'), edge('use', 'end')],
    );

    const result = new GraphSimulator(registry).run(g);
    const fetchStep = result.steps.find((s) => s.nodeId === 'fetch')!;
    expect(fetchStep.bindings).toEqual([
      { property: 'Url', template: 'https://x/{{input.path}}', mockedValue: 'https://x/<mock:input.path>', status: 'mocked' },
    ]);

    const useStep = result.steps.find((s) => s.nodeId === 'use')!;
    expect(useStep.bindings!.find((b) => b.property === 'Url')!.status).toBe('mocked');
    const bad = useStep.bindings!.find((b) => b.property === 'Body')!;
    expect(bad.status).toBe('unresolved');
    expect(bad.problem).toMatch(/no such node/);
  });
});
