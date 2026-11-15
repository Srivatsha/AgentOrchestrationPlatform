// File: terminalNodeType.ts
// The "terminal" node type - a run's end state (matching WorkflowReplayTests' "Completed"/
// "Rejected" nodes, with an optional Outcome="Failed" property). Atlas §02 draws both terminals
// with a heavier stroke than any other node shape - NodeShape.tsx's terminal branch (isTerminalDefinition)
// is what reproduces that. The server's 'control' category also covers fork, join, for-each and call-workflow,
// so 'is this a terminal' is decided by the type id, never by the category.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';

/** The real, replay-proven node type id. */
export const TERMINAL_TYPE_ID = 'terminal';

const schema: JsonSchema = {
  // Tagged 'config' - an authored, fixed choice (not per-run data and not something this node
  // produces as output - a terminal ends the run, it doesn't hand anything to a downstream node).
  Outcome: { type: 'enum', title: 'Outcome', default: 'Succeeded', role: 'config', enumValues: ['Succeeded', 'Failed'] },
};

/**
 * True when a definition is the terminal (run end state) type: the canvas draws it as a circle and the validator and
 * simulator treat it as the run's end. The 'control' category is shared with fork, join, for-each and call-workflow
 * (it mirrors the server descriptors), so the type id is the test.
 * @param definition The node type definition, or undefined for an unknown type.
 * @returns True for the terminal type only.
 */
export function isTerminalDefinition(definition: Pick<INodeTypeDefinition, 'typeId'> | undefined): boolean {
  return definition?.typeId === TERMINAL_TYPE_ID;
}

/** The "terminal" node type definition. */
export const terminalNodeType: INodeTypeDefinition = {
  typeId: TERMINAL_TYPE_ID,
  category: 'control',
  displayName: 'Terminal',
  paletteGroup: 'Flow control',
  /** Exposes this type's fixed property schema (the optional Outcome enum) to the property editor. */
  getPropertySchema: () => schema,
  /**
   * Validates a terminal node's one structural rule.
   *
   * Steps:
   * 1. Skip the generic schema check entirely - Outcome is optional with a default, so there is no
   *    property-level requirement a terminal node can fail.
   * 2. Require zero outgoing edges - UNLESS this specific node is also the graph's own startNodeId.
   *    Added 2026-11-01, fixing a real reported bug: WorkflowStudioPage's own EMPTY_GRAPH seeds every
   *    brand-new workflow with a single node that is BOTH startNodeId AND nodeType 'terminal' (the
   *    "Start / End" placeholder) - so the very first real edge anyone ever added from it, exactly
   *    the first thing a workflow needs to do anything, was unconditionally flagged as this node's
   *    own defect, permanently blocking Publish and halting GraphSimulator one step in (see
   *    GraphSimulator.ts's matching exemption) for literally every workflow ever built from the
   *    default starting graph. A terminal node reached via an INCOMING edge from elsewhere in the
   *    graph is still correctly rejected for having an outgoing edge - only the one playing double
   *    duty as the entry point is exempt, and only for ITS outgoing edge(s).
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues: ValidationIssue[] = [];

    if (node.nodeId === graph.startNodeId) {
      return issues;
    }

    const outgoing = graph.edges.filter((e) => e.fromNodeId === node.nodeId);
    if (outgoing.length > 0) {
      issues.push({
        severity: 'blocking',
        code: 'TERMINAL_HAS_OUTGOING_EDGE',
        message: `Terminal node "${node.nodeId}" has an outgoing edge - a run cannot continue past a terminal.`,
        nodeId: node.nodeId,
      });
    }

    return issues;
  },
};
