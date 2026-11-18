// File: cycles.ts
// Tarjan's strongly-connected-components algorithm over a WorkflowGraph - kept as its own,
// framework-free file because "find every cycle" is a well-known, independently-testable graph
// algorithm, separate from the platform-specific exit-condition RULE that GraphValidator.ts layers
// on top of each SCC this file finds. A "cycle" in this platform's sense (component-technical-
// specification.md §2 Step 3) is exactly a non-trivial strongly-connected component: a self-loop
// (a node with an edge back to itself) or a set of 2+ nodes mutually reachable from one another -
// Tarjan's algorithm finds both in one O(V+E) pass without enumerating every individual simple
// cycle (which is exponential in the worst case and unnecessary here - the exit-condition rule
// only needs to know WHICH nodes are co-cyclic, not every distinct path through them).

import type { WorkflowGraph } from '../types';

/** One non-trivial strongly-connected component: a set of node ids that are all mutually reachable, i.e. a cycle. */
export type CycleComponent = ReadonlySet<string>;

/**
 * Finds every non-trivial strongly-connected component (cycle) in the graph.
 *
 * Steps (standard Tarjan's algorithm):
 * 1. DFS from every unvisited node, assigning each node a discovery index and a "low-link" value
 *    (the smallest index reachable from it, including back-edges).
 * 2. Maintain an explicit stack of nodes currently "on the DFS path, not yet assigned to a
 *    component" - needed to tell a back-edge (part of a cycle) apart from a cross-edge (not).
 * 3. When a node's low-link equals its own index, it roots a strongly-connected component: pop
 *    the stack down to and including that node - every popped node is one component.
 * 4. A component is only reported if it has 2+ nodes, OR it has exactly 1 node that carries a
 *    genuine self-loop edge (fromNodeId === toNodeId === that node) - a lone node with no
 *    self-loop is not a cycle, even though Tarjan's algorithm always produces a trivial
 *    single-node "component" for it.
 */
export function findCycles(graph: WorkflowGraph): CycleComponent[] {
  const adjacency = new Map<string, string[]>();
  for (const node of graph.nodes) {
    adjacency.set(node.nodeId, []);
  }
  const selfLoopNodes = new Set<string>();
  for (const edge of graph.edges) {
    adjacency.get(edge.fromNodeId)?.push(edge.toNodeId);
    if (edge.fromNodeId === edge.toNodeId) {
      selfLoopNodes.add(edge.fromNodeId);
    }
  }

  let nextIndex = 0;
  const index = new Map<string, number>();
  const lowLink = new Map<string, number>();
  const onStack = new Set<string>();
  const stack: string[] = [];
  const components: CycleComponent[] = [];

  /** Tarjan's own recursive DFS step for one node - assigns its index/low-link, recurses into unvisited successors, and, if this node roots a strongly-connected component, pops and records it (see this file's own Steps comment above for the full algorithm). */
  function strongConnect(nodeId: string): void {
    index.set(nodeId, nextIndex);
    lowLink.set(nodeId, nextIndex);
    nextIndex += 1;
    stack.push(nodeId);
    onStack.add(nodeId);

    for (const successor of adjacency.get(nodeId) ?? []) {
      if (!index.has(successor)) {
        strongConnect(successor);
        lowLink.set(nodeId, Math.min(lowLink.get(nodeId)!, lowLink.get(successor)!));
      } else if (onStack.has(successor)) {
        lowLink.set(nodeId, Math.min(lowLink.get(nodeId)!, index.get(successor)!));
      }
    }

    if (lowLink.get(nodeId) === index.get(nodeId)) {
      const component = new Set<string>();
      let popped: string;
      do {
        popped = stack.pop()!;
        onStack.delete(popped);
        component.add(popped);
      } while (popped !== nodeId);

      if (component.size > 1 || (component.size === 1 && selfLoopNodes.has(nodeId))) {
        components.push(component);
      }
    }
  }

  for (const node of graph.nodes) {
    if (!index.has(node.nodeId)) {
      strongConnect(node.nodeId);
    }
  }

  return components;
}
