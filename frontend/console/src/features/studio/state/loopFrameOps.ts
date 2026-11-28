// File: loopFrameOps.ts
// The graph edits behind For Each frame authoring, as pure functions from a graph to a list of ordinary graph actions
// (applied with APPLY_BATCH, so each gesture is ONE undo step through the existing history reducer):
//   * planAddNext        - "+" on a step: after the last body step the new step stays inside the loop (the line back to the
//                          For Each moves to the new step); "+" on an empty For Each starts its body.
//   * planDropIntoLoop   - a loose step dropped inside the frame: wired from the For Each (OnSuccess), line back added.
//   * planDragOutOfLoop  - a body step dragged out of the frame: its neighbours are joined up (the loop-back repaired) and the
//                          step is reconnected after the loop (Always).
// Nothing here stores frame data: membership is always derived from the edges (domain/loops/loopMembership.ts).

import type { EdgeConditionType, GraphEdge, GraphNode, WorkflowGraph } from '../domain/types';
import { FOR_EACH_TYPE_ID } from '../domain/nodeTypes/forEachNodeType';
import { maxItemsDefaultFor } from '../domain/loops/forEachDefaults';
import { deriveLoopMemberships } from '../domain/loops/loopMembership';
import { applyGraphEdit } from './graphHistoryReducer';
import type { BatchableAction } from './graphSelectionOps';

/** Hands out edge ids that do not collide with the graph's own or with ones already handed out. */
class EdgeIds {
  private readonly used: Set<string>;

  constructor(graph: WorkflowGraph) {
    this.used = new Set(graph.edges.map((e) => e.edgeId));
  }

  /** A fresh id `e-<from>-<to>-<n>`, the same shape the canvas uses for every other edge. */
  next(from: string, to: string): string {
    let n = 1;
    while (this.used.has(`e-${from}-${to}-${n}`)) n += 1;
    const id = `e-${from}-${to}-${n}`;
    this.used.add(id);
    return id;
  }
}

/** Builds an ADD_EDGE action. */
function addEdge(ids: EdgeIds, from: string, to: string, conditionType: EdgeConditionType): BatchableAction {
  return { type: 'ADD_EDGE', edge: { edgeId: ids.next(from, to), fromNodeId: from, toNodeId: to, conditionType } };
}

/** True when the graph already has an edge with these two ends and this condition. */
function hasEdge(graph: WorkflowGraph, from: string, to: string, conditionType: EdgeConditionType): boolean {
  return graph.edges.some((e) => e.fromNodeId === from && e.toNodeId === to && e.conditionType === conditionType);
}

/**
 * The edits for "add a step after this one".
 * @param graph The graph before the edit.
 * @param fromNodeId The step whose "+" was used.
 * @param node The new step, already built (id, type, properties).
 * @returns Actions for one APPLY_BATCH. Always starts with the new node and its first edge.
 * @remarks
 * Steps:
 * 1. A For Each with no body line: the new step becomes the body (OnSuccess from the loop) and gets the line back to the loop.
 * 2. A body step that has the line back to a For Each: the new step is inserted on that line, so it stays inside the frame (the old line is removed; the new step takes its condition from the step and sends OnSuccess back to the loop).
 * 3. Anything else: the new step hangs off the step with an Always edge, as before.
 * 4. If the new step is a For Each, give it Max items from the step before it (a Read table's Max rows).
 */
export function planAddNext(graph: WorkflowGraph, fromNodeId: string, node: GraphNode): BatchableAction[] {
  const ids = new EdgeIds(graph);
  const from = graph.nodes.find((n) => n.nodeId === fromNodeId);
  const actions: BatchableAction[] = [];
  const memberships = deriveLoopMemberships(graph);

  const hasBody = graph.edges.some((e) => e.fromNodeId === fromNodeId && e.conditionType === 'OnSuccess');
  const loopBack = memberships.flatMap((m) => m.loopBackEdges).find((e) => e.fromNodeId === fromNodeId);
  if (from?.nodeType === FOR_EACH_TYPE_ID && !hasBody) {
    actions.push({ type: 'ADD_NODE_WITH_EDGE', node, edge: { edgeId: ids.next(fromNodeId, node.nodeId), fromNodeId, toNodeId: node.nodeId, conditionType: 'OnSuccess' } });
    actions.push(addEdge(ids, node.nodeId, fromNodeId, 'OnSuccess'));
  } else if (loopBack) {
    actions.push({ type: 'REMOVE_EDGE', edgeId: loopBack.edgeId });
    actions.push({ type: 'ADD_NODE_WITH_EDGE', node, edge: { edgeId: ids.next(fromNodeId, node.nodeId), fromNodeId, toNodeId: node.nodeId, conditionType: loopBack.conditionType } });
    actions.push(addEdge(ids, node.nodeId, loopBack.toNodeId, 'OnSuccess'));
  } else {
    actions.push({ type: 'ADD_NODE_WITH_EDGE', node, edge: { edgeId: ids.next(fromNodeId, node.nodeId), fromNodeId, toNodeId: node.nodeId, conditionType: 'Always' } });
  }

  if (node.nodeType === FOR_EACH_TYPE_ID) {
    const after = actions.reduce<WorkflowGraph>((g, a) => applyGraphEdit(g, a), graph);
    const defaults = maxItemsDefaultFor(after, node.nodeId);
    if (defaults) actions.push({ type: 'UPDATE_NODE_PROPERTIES', nodeId: node.nodeId, properties: defaults });
  }
  return actions;
}

/**
 * The edits for changing one property of a step.
 * @param graph The graph before the edit.
 * @param nodeId The step being edited.
 * @param key The property key.
 * @param value The new value.
 * @returns The property update, plus (for a For Each whose Source is set to the previous step) a Max items default taken from the step before it. Always at least the one update.
 * @remarks Steps: build the plain update; for loop.foreach with key Source and value previous, apply it to a copy of the graph and ask for the Max items default (an author-set value is never overwritten); append that update when there is one.
 */
export function planPropertyChange(graph: WorkflowGraph, nodeId: string, key: string, value: string): BatchableAction[] {
  const update: BatchableAction = { type: 'UPDATE_NODE_PROPERTIES', nodeId, properties: { [key]: value } };
  const node = graph.nodes.find((n) => n.nodeId === nodeId);
  if (!node || node.nodeType !== FOR_EACH_TYPE_ID || key !== 'Source' || value !== 'previous') return [update];
  const defaults = maxItemsDefaultFor(applyGraphEdit(graph, update), nodeId);
  return defaults ? [update, { type: 'UPDATE_NODE_PROPERTIES', nodeId, properties: defaults }] : [update];
}

/**
 * The edits for dropping a loose step into a For Each's frame.
 * @param graph The graph before the drop.
 * @param loopNodeId The For Each whose frame received the step.
 * @param nodeId The step that was dropped.
 * @returns Actions for one APPLY_BATCH, or null when the drop is not a plain "wire this loose step in" (see steps).
 * @remarks
 * Steps:
 * 1. Refuse (null) unless the loop is a For Each, the step exists, is not the loop, is not already inside it and has no edges of its own. A step that is already wired elsewhere keeps its wiring; dragging it over a frame changes nothing.
 * 2. An empty frame: OnSuccess from the For Each to the step (the body entry), and OnSuccess from the step back to the For Each.
 * 3. A frame with a body: the step goes at the end. The first line back to the For Each is replaced by a line from the step it came from to the new step (same condition) and OnSuccess from the new step to the For Each. A body with no line back is extended from a body step that has no outgoing line, else refused.
 */
export function planDropIntoLoop(graph: WorkflowGraph, loopNodeId: string, nodeId: string): BatchableAction[] | null {
  const loop = graph.nodes.find((n) => n.nodeId === loopNodeId);
  const node = graph.nodes.find((n) => n.nodeId === nodeId);
  if (!loop || loop.nodeType !== FOR_EACH_TYPE_ID || !node || nodeId === loopNodeId) return null;
  if (graph.edges.some((e) => e.fromNodeId === nodeId || e.toNodeId === nodeId)) return null;
  const membership = deriveLoopMemberships(graph).find((m) => m.loopNodeId === loopNodeId);
  if (!membership || membership.memberIds.includes(nodeId)) return null;
  const ids = new EdgeIds(graph);

  if (membership.memberIds.length === 0) {
    if (graph.edges.some((e) => e.fromNodeId === loopNodeId && e.conditionType === 'OnSuccess')) return null;
    return [addEdge(ids, loopNodeId, nodeId, 'OnSuccess'), addEdge(ids, nodeId, loopNodeId, 'OnSuccess')];
  }
  const back = membership.loopBackEdges[0];
  if (back) {
    return [{ type: 'REMOVE_EDGE', edgeId: back.edgeId }, addEdge(ids, back.fromNodeId, nodeId, back.conditionType), addEdge(ids, nodeId, loopNodeId, 'OnSuccess')];
  }
  const deadEnd = membership.memberIds.find((id) => !graph.edges.some((e) => e.fromNodeId === id));
  if (!deadEnd) return null;
  return [addEdge(ids, deadEnd, nodeId, 'Always'), addEdge(ids, nodeId, loopNodeId, 'OnSuccess')];
}

/**
 * The edits for dragging a body step out of a For Each's frame.
 * @param graph The graph before the drag.
 * @param loopNodeId The For Each the step was inside.
 * @param nodeId The step that was dragged out.
 * @returns Actions for one APPLY_BATCH, or null when the step is not inside that loop.
 * @remarks
 * Steps:
 * 1. Remove every line into and out of the step.
 * 2. Join its neighbours: each step that led into it now leads to each step it led to, with the condition of the line that came in. A loop that shrinks to nothing (the step led only back to the For Each and came only from it) simply ends up with an empty body. This is what repairs the loop-back when the dragged step was the last one.
 * 3. Reconnect the step after the loop with an Always edge from the For Each. If the For Each already had an Always line to a step, the dragged step goes between: loop to step, step to that following step.
 */
export function planDragOutOfLoop(graph: WorkflowGraph, loopNodeId: string, nodeId: string): BatchableAction[] | null {
  const membership = deriveLoopMemberships(graph).find((m) => m.loopNodeId === loopNodeId);
  if (!membership || !membership.memberIds.includes(nodeId)) return null;
  const ids = new EdgeIds(graph);
  const incoming = graph.edges.filter((e) => e.toNodeId === nodeId && e.fromNodeId !== nodeId);
  const outgoing = graph.edges.filter((e) => e.fromNodeId === nodeId && e.toNodeId !== nodeId);
  const actions: BatchableAction[] = [];
  for (const edge of [...incoming, ...outgoing]) actions.push({ type: 'REMOVE_EDGE', edgeId: edge.edgeId });

  const added: GraphEdge[] = [];
  for (const into of incoming) {
    for (const out of outgoing) {
      if (into.fromNodeId === out.toNodeId && into.fromNodeId === loopNodeId) continue;
      const condition = out.toNodeId === loopNodeId ? out.conditionType : into.conditionType;
      if (hasEdge(graph, into.fromNodeId, out.toNodeId, condition)) continue;
      if (added.some((a) => a.fromNodeId === into.fromNodeId && a.toNodeId === out.toNodeId && a.conditionType === condition)) continue;
      // A line that ends at the loop is the repaired loop-back: it keeps the loop-back's own condition.
      const action = addEdge(ids, into.fromNodeId, out.toNodeId, out.toNodeId === loopNodeId ? out.conditionType : into.conditionType);
      if (action.type === 'ADD_EDGE') added.push(action.edge);
      actions.push(action);
    }
  }

  const exit = graph.edges.find((e) => e.fromNodeId === loopNodeId && e.conditionType === 'Always' && e.toNodeId !== nodeId);
  if (exit) {
    actions.push({ type: 'REMOVE_EDGE', edgeId: exit.edgeId });
    actions.push(addEdge(ids, loopNodeId, nodeId, 'Always'));
    actions.push(addEdge(ids, nodeId, exit.toNodeId, 'Always'));
  } else {
    actions.push(addEdge(ids, loopNodeId, nodeId, 'Always'));
  }
  return actions;
}
