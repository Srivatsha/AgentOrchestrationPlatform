// File: terminalNodeType.ts
// The "terminal" node type - a run's end state (matching WorkflowReplayTests' "Completed"/
// "Rejected" nodes, with an optional Outcome="Failed" property). Atlas §02 draws both terminals
// with a heavier stroke than any other node shape - NodeShape.tsx's own "category === 'control'"
// branch is what reproduces that, this file just declares the category.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';

/** The real, replay-proven node type id. */
export const TERMINAL_TYPE_ID = 'terminal';

const schema: JsonSchema = {
  // Tagged 'config' - an authored, fixed choice (not per-run data and not something this node
  // produces as output - a terminal ends the run, it doesn't hand anything to a downstream node).
  Outcome: { type: 'enum', title: 'Outcome', default: 'Succeeded', role: 'config', enumValues: ['Succeeded', 'Failed'] },
};

/** The "terminal" node type definition. */
export const terminalNodeType: INodeTypeDefinition = {
  typeId: TERMINAL_TYPE_ID,
  category: 'control',
  displayName: 'Terminal',
  /** Exposes this type's fixed property schema (the optional Outcome enum) to the property editor. */
  getPropertySchema: () => schema,
  /**
   * Validates a terminal node's one structural rule.
   *
   * Steps:
   * 1. Skip the generic schema check entirely - Outcome is optional with a default, so there is no
   *    property-level requirement a terminal node can fail.
   * 2. Require zero outgoing edges: a run cannot continue past a terminal, so any outgoing edge
   *    here is itself the defect, independent of any property value.
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues: ValidationIssue[] = [];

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
