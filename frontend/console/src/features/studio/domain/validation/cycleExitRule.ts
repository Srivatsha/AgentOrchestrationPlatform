// File: cycleExitRule.ts
// THE platform's primary safety gate, isolated into its own file precisely because its correct
// reading is NOT the literal spec text - this file's header is where that divergence is recorded,
// per this chunk's dispatch brief: "Document this reasoning in the validator's own file header,
// since the literal spec wording differs."
//
// component-technical-specification.md §2 Step 3 says: "For every cycle detected in the graph,
// confirm at least one EDGE in the cycle carries an exit condition or iteration cap." Read
// literally, "an edge in the cycle" means a cycle-INTERNAL edge (one whose both endpoints are
// cycle members) must itself be non-Always or carry a cap. But atlas §02's own figcaption says the
// Validate -> Fix loop "repeats until data is valid, WITH NO FIXED RETRY COUNT BAKED INTO THE
// GRAPH" - and in that graph, the cycle is exactly {Validate, DataValidDecision, FixTransform}
// (Validate -Always-> DataValidDecision -OnFailure-> FixTransform -Always-> Validate); the ONLY
// non-Always edge touching this cycle is DataValidDecision -OnSuccess-> HumanApproval, which
// leaves the cycle entirely - it is not "an edge in the cycle" under the literal reading, it is an
// ESCAPE edge. A literal "edge in the cycle" reading would therefore reject the exact graph this
// chunk's own Definition of Done requires to validate cleanly, with zero blocking issues.
//
// BINDING INTERPRETATION (Architect decision (1), recorded at this chunk's dispatch, holding
// post-completion review to this exact reading): a cycle passes validation iff
//   (a) at least one node IN the cycle has an outgoing edge to a node OUTSIDE the cycle whose
//       condition is not "Always" (a genuine escape hatch - the run can leave the loop), OR
//   (b) at least one node IN the cycle declares an explicit iteration cap via
//       MAX_ITERATIONS_PROPERTY_KEY (types.ts) - Architect decision (2): this lives in a NODE's
//       properties bag, never an edge field, since GraphEdge carries no property bag on the real
//       wire shape (SaveDraftHttpRequest's GraphEdgeHttpDto has no Properties member) and would
//       silently drop an edge-level cap on save.
// A cycle satisfying neither is a BLOCKING issue, never a soft warning - per this chunk's Scope
// ("Every loop-forming edge is required to carry an exit condition or iteration cap at authoring
// time - this is the platform's primary defense against an unbounded cyclic graph") and its
// second "Do not" ("Do not defer loop-exit-condition validation to runtime").

import { FOR_EACH_TYPE_ID } from '../nodeTypes/forEachNodeType';
import { getDeclaredIterationCap, type ValidationIssue, type WorkflowGraph } from '../types';
import type { CycleComponent } from './cycles';

/**
 * Checks one detected cycle against the binding exit-condition rule above.
 *
 * Steps:
 * 1. Look for a non-Always outgoing edge from any cycle member to a node outside the cycle
 *    (condition (a)).
 * 2. If none exists, look for an explicit MaxIterations declaration on any cycle member
 *    (condition (b)).
 * 3. If neither holds, return one blocking ValidationIssue naming every node in the cycle, so the
 *    ValidationPanel can highlight the whole loop at once rather than one arbitrary member.
 */
export function checkCycleHasExit(cycle: CycleComponent, graph: WorkflowGraph): ValidationIssue[] {
  const hasEscapeEdge = graph.edges.some(
    (edge) => cycle.has(edge.fromNodeId) && !cycle.has(edge.toNodeId) && edge.conditionType !== 'Always',
  );
  if (hasEscapeEdge) {
    return [];
  }

  // A loop.foreach node inside the cycle IS the explicit bound: the runner enforces its MaxItems
  // (default 50, ceiling 500) and fails the node rather than iterating past it, so the cycle it
  // forms (body loops back to the for-each node) can never run unbounded. Without this exemption
  // every for-each body would be rejected as CYCLE_NO_EXIT, since its after-loop edge is Always.
  const containsForEach = graph.nodes.some((node) => cycle.has(node.nodeId) && node.nodeType === FOR_EACH_TYPE_ID);
  if (containsForEach) {
    return [];
  }

  const hasIterationCap = graph.nodes.some((node) => cycle.has(node.nodeId) && getDeclaredIterationCap(node) !== null);
  if (hasIterationCap) {
    return [];
  }

  const memberIds = Array.from(cycle).sort();
  return [
    {
      severity: 'blocking',
      code: 'CYCLE_NO_EXIT',
      message:
        `Cycle [${memberIds.join(' -> ')}] has no escape: no cycle member has a non-Always edge leaving the cycle, ` +
        'and no cycle member declares an explicit MaxIterations cap. An unbounded cycle may never terminate.',
      nodeId: memberIds[0],
    },
  ];
}
