/**
 * File: graphDiff.test.ts
 * Pins the structured version-compare behaviour: what counts as added / removed / changed, which
 * property changed, edge handling, and that identical graphs produce an empty diff.
 */
import { describe, expect, it } from 'vitest';
import type { GraphEdge, GraphNode, WorkflowGraph } from '../types';
import { diffGraphs } from './graphDiff';

const node = (nodeId: string, props: Record<string, string> = {}, extra: Partial<GraphNode> = {}): GraphNode => ({
  nodeId,
  nodeType: 'toolkit-http',
  displayName: nodeId,
  properties: props,
  ...extra,
});
const edge = (edgeId: string, from: string, to: string, conditionType: GraphEdge['conditionType'] = 'Always'): GraphEdge => ({
  edgeId,
  fromNodeId: from,
  toNodeId: to,
  conditionType,
});
const graph = (nodes: GraphNode[], edges: GraphEdge[], startNodeId = nodes[0]?.nodeId ?? 'a'): WorkflowGraph => ({ startNodeId, nodes, edges });

describe('diffGraphs', () => {
  it('reports identical graphs as empty', () => {
    const g = graph([node('a', { url: 'x' }), node('b')], [edge('e1', 'a', 'b')]);
    const diff = diffGraphs(g, structuredClone(g));
    expect(diff.isEmpty).toBe(true);
    expect(diff.nodes).toEqual([]);
    expect(diff.edges).toEqual([]);
    expect(diff.startNode).toBeNull();
  });

  it('reports added and removed nodes by id', () => {
    const older = graph([node('a'), node('b')], []);
    const newer = graph([node('a'), node('c')], [], 'a');
    const diff = diffGraphs(older, newer);
    expect(diff.nodes.map((n) => [n.kind, n.nodeId])).toEqual([
      ['added', 'c'],
      ['removed', 'b'],
    ]);
    expect(diff.isEmpty).toBe(false);
  });

  it('reports exactly which properties changed, were added, or were removed', () => {
    const older = graph([node('a', { url: 'http://old', keep: '1', gone: 'x' })], []);
    const newer = graph([node('a', { url: 'http://new', keep: '1', fresh: 'y' })], []);
    const diff = diffGraphs(older, newer);
    expect(diff.nodes).toHaveLength(1);
    const change = diff.nodes[0];
    expect(change.kind).toBe('changed');
    if (change.kind !== 'changed') throw new Error('unreachable');
    expect(change.changes).toEqual([
      { field: 'property', key: 'fresh', before: undefined, after: 'y' },
      { field: 'property', key: 'gone', before: 'x', after: undefined },
      { field: 'property', key: 'url', before: 'http://old', after: 'http://new' },
    ]);
  });

  it('reports a node type change and a display name change', () => {
    const older = graph([node('a', {}, { nodeType: 'decision', displayName: 'Old' })], []);
    const newer = graph([node('a', {}, { nodeType: 'terminal', displayName: 'New' })], []);
    const diff = diffGraphs(older, newer);
    const change = diff.nodes[0];
    if (change.kind !== 'changed') throw new Error('expected changed');
    expect(change.changes.map((c) => c.field)).toEqual(['nodeType', 'displayName']);
  });

  it('treats a missing display name and an empty one as the same', () => {
    const older = graph([node('a', {}, { displayName: undefined })], []);
    const newer = graph([node('a', {}, { displayName: '' })], []);
    expect(diffGraphs(older, newer).isEmpty).toBe(true);
  });

  it('reports added, removed and changed edges', () => {
    const nodes = [node('a'), node('b'), node('c')];
    const older = graph(nodes, [edge('e1', 'a', 'b'), edge('e2', 'b', 'c'), edge('e3', 'a', 'c')]);
    const newer = graph(nodes, [edge('e1', 'a', 'b', 'OnSuccess'), edge('e3', 'a', 'c'), edge('e4', 'c', 'a')]);
    const diff = diffGraphs(older, newer);
    expect(diff.edges.map((e) => [e.kind, e.edgeId])).toEqual([
      ['changed', 'e1'],
      ['added', 'e4'],
      ['removed', 'e2'],
    ]);
  });

  it('reports a changed start node', () => {
    const nodes = [node('a'), node('b')];
    const diff = diffGraphs(graph(nodes, [], 'a'), graph(nodes, [], 'b'));
    expect(diff.startNode).toEqual({ before: 'a', after: 'b' });
    expect(diff.isEmpty).toBe(false);
  });

  it('is direction-sensitive: swapping the arguments swaps added and removed', () => {
    const one = graph([node('a')], []);
    const two = graph([node('a'), node('b')], []);
    expect(diffGraphs(one, two).nodes[0].kind).toBe('added');
    expect(diffGraphs(two, one).nodes[0].kind).toBe('removed');
  });
});
