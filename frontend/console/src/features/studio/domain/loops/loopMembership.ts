// File: loopMembership.ts
// Which steps belong to which For Each, worked out from the graph every time and never stored. The saved graph keeps
// only nodes and edges; a For Each's frame on the canvas, the "Row n of m" progress on the run page and the
// promotion warnings are all derived here, so there is no second copy that can drift from what undo and the
// runner see.
//
// The meaning of the edges is the runner's (WorkflowOrchestration.ControlFlow.cs, ExecuteForEachAsync):
//   * the ONE OnSuccess edge out of a loop.foreach is the body entry;
//   * a normal edge from a body step back to the loop.foreach ends an iteration (the loop-back);
//   * an Always edge leaves to the step after the loop; an OnFailure edge handles a failed loop.
// A step is a MEMBER when it can be reached from the body entry without passing through the loop, and can reach the
// loop again (so it really is part of the repeated body). The after-loop and failure targets are never members.

import type { GraphEdge, WorkflowGraph } from '../types';
import { FOR_EACH_TYPE_ID } from '../nodeTypes/forEachNodeType';
import { canReach } from '../nodeTypes/graphQueries';

/** What the graph says about one For Each node. */
export interface LoopMembership {
  /** The loop.foreach node. */
  readonly loopNodeId: string;
  /** The first body step (target of the OnSuccess edge), or null when there is no body edge or it points at the loop itself. */
  readonly bodyEntryId: string | null;
  /** The steps repeated for each item, in discovery order from the body entry. Empty for an empty frame. */
  readonly memberIds: readonly string[];
  /** Edges from a member to a step after (or beside) the loop, other than the loop-back: they leave the loop part-way through an iteration. */
  readonly leavingEdges: readonly GraphEdge[];
  /** Members whose edge back to the loop closes an iteration (the "last" body steps). */
  readonly loopBackSourceIds: readonly string[];
  /** The loop-back edges themselves (member to the loop). */
  readonly loopBackEdges: readonly GraphEdge[];
  /** The edges that run after the loop: the loop's Always edges. */
  readonly exitEdges: readonly GraphEdge[];
}

/**
 * Works out the membership of every For Each node in the graph.
 * @param graph The workflow graph (any shape; it need not be valid).
 * @returns One entry per loop.foreach node, in node order.
 * @remarks
 * Steps:
 * 1. For each loop.foreach node, find the body entry: the target of its first OnSuccess edge. No such edge, or one that points back at the loop, means an empty body.
 * 2. Mark the loop's after-loop targets (Always edges) and failure targets (OnFailure edges) as outside: a walk never enters them.
 * 3. Walk forward from the body entry. At each step, an edge back to this loop is the loop-back and is recorded and not followed; an edge into an outside target is recorded as leaving and not followed; any other target is followed. A visited set makes cycles other than the loop-back harmless.
 * 4. A visited step is a member only when it can reach the loop again (the body entry always counts, so a body that forgot its loop-back still shows). A step that cannot is treated as outside, and the edge into it from a member is recorded as leaving.
 * 5. A nested For Each is walked like any step: its own body and loop-back belong to it, and its Always edge continues the outer body.
 * 6. Missing nodes or edges (a dangling edge) are skipped, never an error.
 */
export function deriveLoopMemberships(graph: WorkflowGraph): LoopMembership[] {
  const nodeIds = new Set(graph.nodes.map((n) => n.nodeId));
  const outgoing = new Map<string, GraphEdge[]>();
  for (const edge of graph.edges) {
    if (!nodeIds.has(edge.fromNodeId) || !nodeIds.has(edge.toNodeId)) continue;
    const list = outgoing.get(edge.fromNodeId);
    if (list) list.push(edge);
    else outgoing.set(edge.fromNodeId, [edge]);
  }

  const result: LoopMembership[] = [];
  for (const loop of graph.nodes) {
    if (loop.nodeType !== FOR_EACH_TYPE_ID) continue;
    const loopId = loop.nodeId;
    const loopEdges = outgoing.get(loopId) ?? [];
    const bodyEdge = loopEdges.find((e) => e.conditionType === 'OnSuccess');
    const bodyEntryId = bodyEdge && bodyEdge.toNodeId !== loopId ? bodyEdge.toNodeId : null;
    const exitEdges = loopEdges.filter((e) => e.conditionType === 'Always');
    const outside = new Set(loopEdges.filter((e) => e.conditionType !== 'OnSuccess' && e.toNodeId !== loopId).map((e) => e.toNodeId));

    const members: string[] = [];
    const leaving: GraphEdge[] = [];
    const loopBacks: GraphEdge[] = [];
    const visited = new Set<string>();
    const rejected = new Set<string>();
    if (bodyEntryId !== null && !outside.has(bodyEntryId)) {
      const stack = [bodyEntryId];
      while (stack.length > 0) {
        const current = stack.pop()!;
        if (visited.has(current) || rejected.has(current)) continue;
        if (current !== bodyEntryId && !canReach(graph, current, loopId)) {
          rejected.add(current);
          continue;
        }
        visited.add(current);
        members.push(current);
        for (const edge of outgoing.get(current) ?? []) {
          if (edge.toNodeId === loopId) loopBacks.push(edge);
          else if (outside.has(edge.toNodeId)) leaving.push(edge);
          else stack.push(edge.toNodeId);
        }
      }
    }
    // A member's edge into a step that was rejected (it cannot come back to the loop) leaves the loop too.
    const memberSet = new Set(members);
    for (const id of members) {
      for (const edge of outgoing.get(id) ?? []) {
        if (rejected.has(edge.toNodeId) && !leaving.includes(edge)) leaving.push(edge);
      }
    }
    result.push({
      loopNodeId: loopId,
      bodyEntryId,
      memberIds: members.filter((id) => memberSet.has(id)),
      leavingEdges: leaving,
      loopBackSourceIds: Array.from(new Set(loopBacks.map((e) => e.fromNodeId))),
      loopBackEdges: loopBacks,
      exitEdges,
    });
  }
  return result;
}

/** Membership of one loop, or null when the node is not a For Each. */
export function loopMembershipOf(graph: WorkflowGraph, loopNodeId: string): LoopMembership | null {
  return deriveLoopMemberships(graph).find((m) => m.loopNodeId === loopNodeId) ?? null;
}

/**
 * The loop frames that contain a node, innermost first.
 * @param memberships Result of {@link deriveLoopMemberships}.
 * @param nodeId The node to look up.
 * @returns The loop ids whose body holds the node, from the smallest body to the largest.
 */
export function loopsContaining(memberships: readonly LoopMembership[], nodeId: string): string[] {
  return memberships
    .filter((m) => m.memberIds.includes(nodeId))
    .sort((a, b) => a.memberIds.length - b.memberIds.length)
    .map((m) => m.loopNodeId);
}
