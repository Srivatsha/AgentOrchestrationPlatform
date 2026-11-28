// File: loopFixtures.ts
// Small graphs shared by the For Each frame tests: a Read table feeding a For Each with a two-step body and an
// after-loop step, plus builders for variations (empty body, nesting, a step that leaves the loop). Test support only.

import type { EdgeConditionType, GraphEdge, GraphNode, WorkflowGraph } from '../types';

/** Builds a node. */
export function node(nodeId: string, nodeType = 'tool.run', properties: Record<string, string> = {}, displayName?: string): GraphNode {
  return { nodeId, nodeType, displayName, properties };
}

/** Builds an edge with a readable id. */
export function edge(from: string, to: string, conditionType: EdgeConditionType = 'Always', edgeId = `e-${from}-${to}`): GraphEdge {
  return { edgeId, fromNodeId: from, toNodeId: to, conditionType };
}

/** Read table (read) -> For Each (loop) -> body a -> b -> back to loop; loop -Always-> end. */
export function rowsLoopGraph(over: { readProps?: Record<string, string>; loopProps?: Record<string, string> } = {}): WorkflowGraph {
  return {
    startNodeId: 'read',
    nodes: [
      node('read', 'file.read_table', over.readProps ?? {}, 'Read attachment'),
      node('loop', 'loop.foreach', over.loopProps ?? {}, 'Each row'),
      node('a', 'tool.run', {}, 'Check'),
      node('b', 'tool.run', {}, 'Post'),
      node('end', 'terminal.end', {}, 'Done'),
    ],
    edges: [edge('read', 'loop'), edge('loop', 'a', 'OnSuccess'), edge('a', 'b'), edge('b', 'loop', 'OnSuccess'), edge('loop', 'end', 'Always')],
  };
}

/** A For Each with no body at all: read -> loop -Always-> end. */
export function emptyLoopGraph(): WorkflowGraph {
  return {
    startNodeId: 'read',
    nodes: [node('read', 'file.read_table'), node('loop', 'loop.foreach'), node('end', 'terminal.end')],
    edges: [edge('read', 'loop'), edge('loop', 'end', 'Always')],
  };
}

/** An outer loop whose body holds an inner loop: read -> outer -> inner -> x -> inner; inner -Always-> y -> outer; outer -Always-> end. */
export function nestedLoopGraph(): WorkflowGraph {
  return {
    startNodeId: 'read',
    nodes: [node('read', 'file.read_table'), node('outer', 'loop.foreach'), node('inner', 'loop.foreach'), node('x'), node('y'), node('end', 'terminal.end')],
    edges: [
      edge('read', 'outer'),
      edge('outer', 'inner', 'OnSuccess'),
      edge('inner', 'x', 'OnSuccess'),
      edge('x', 'inner', 'OnSuccess'),
      edge('inner', 'y', 'Always'),
      edge('y', 'outer', 'OnSuccess'),
      edge('outer', 'end', 'Always'),
    ],
  };
}
