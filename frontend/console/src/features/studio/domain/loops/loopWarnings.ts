// File: loopWarnings.ts
// The three plain-language promotion warnings about a For Each frame. They are warnings, never blocking: the graph
// still runs, but the author most likely meant something else. Each carries a node id, so a click in the validation
// panel selects the step to look at.
//   LOOP_FRAME_EMPTY          the loop has no steps inside it.
//   LOOP_STEP_LEAVES_LOOP     a step inside the loop has a line that goes out of the loop other than back to it.
//   LOOP_MAX_ITEMS_TOO_LOW    "Max items" is lower than what the step before can return (a Read table's Max rows).

import type { ValidationIssue, WorkflowGraph } from '../types';
import { effectiveMaxItems, itemsAvailableFrom, previousStepOf } from './forEachDefaults';
import { deriveLoopMemberships } from './loopMembership';

/**
 * Finds the For Each frame warnings in a graph.
 * @param graph The workflow graph.
 * @returns Warning issues in loop order; none for a graph without For Each steps.
 * @remarks
 * Steps:
 * 1. Derive each loop's members from the graph.
 * 2. No members: one LOOP_FRAME_EMPTY on the loop.
 * 3. Each edge from a member to a step after or beside the loop (not the loop-back): one LOOP_STEP_LEAVES_LOOP on the member, naming where it leads.
 * 4. When the previous step is a Read table, its Max rows exceeds the loop's effective Max items (an unset value counts as 50): one LOOP_MAX_ITEMS_TOO_LOW on the loop. A larger collection would fail the loop, never be cut short.
 */
export function loopFrameWarnings(graph: WorkflowGraph): ValidationIssue[] {
  const issues: ValidationIssue[] = [];
  for (const membership of deriveLoopMemberships(graph)) {
    const loop = graph.nodes.find((n) => n.nodeId === membership.loopNodeId);
    if (!loop) continue;
    const loopName = loop.displayName?.trim() || loop.nodeId;

    if (membership.memberIds.length === 0) {
      issues.push({
        severity: 'warning',
        code: 'LOOP_FRAME_EMPTY',
        message: `The For Each "${loopName}" has no steps inside it. Drop a step into its frame, or use the + on the For Each, so there is something to repeat for each item.`,
        nodeId: loop.nodeId,
      });
    }

    for (const edge of membership.leavingEdges) {
      const from = graph.nodes.find((n) => n.nodeId === edge.fromNodeId);
      const to = graph.nodes.find((n) => n.nodeId === edge.toNodeId);
      issues.push({
        severity: 'warning',
        code: 'LOOP_STEP_LEAVES_LOOP',
        message: `"${from?.displayName?.trim() || edge.fromNodeId}" is inside the loop "${loopName}" but also leads to "${to?.displayName?.trim() || edge.toNodeId}", which is not repeated. Only the line back to the For Each should leave a step in the loop; the step after the loop hangs off the For Each itself.`,
        nodeId: edge.fromNodeId,
        edgeId: edge.edgeId,
      });
    }

    const available = itemsAvailableFrom(previousStepOf(graph, loop.nodeId));
    const source = (loop.properties['Source'] ?? '').trim();
    if (available !== null && (source === '' || source === 'previous') && effectiveMaxItems(loop) < available) {
      issues.push({
        severity: 'warning',
        code: 'LOOP_MAX_ITEMS_TOO_LOW',
        message: `"${loopName}" allows at most ${effectiveMaxItems(loop)} items, but the step before it can return up to ${available}. A bigger list makes the loop fail instead of being cut short. Raise Max items (up to 500) or lower the Max rows of the step before.`,
        nodeId: loop.nodeId,
      });
    }
  }
  return issues;
}
