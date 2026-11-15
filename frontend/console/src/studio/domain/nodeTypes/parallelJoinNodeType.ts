// File: parallelJoinNodeType.ts
// The "parallel.join" node type: the barrier where a fork's branches converge. At runtime a branch
// stops BEFORE executing the join; once every branch of the owning fork has arrived, the join emits
// {"branches":[{"nodeId","output"}...]} (in fork-edge order) and the run continues along the join's
// outgoing edges. A join reached without an owning fork fails at runtime, so it is rejected here.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { canReach, incomingEdges, outgoingEdges } from './graphQueries';
import { PARALLEL_FORK_TYPE_ID } from './parallelForkNodeType';

/** Must match ControlNodeTypes.Join in the Agent Runner. */
export const PARALLEL_JOIN_TYPE_ID = 'parallel.join';

const schema: JsonSchema = {};

/** What a join produces: one entry per arrived branch (authoring-time documentation only). */
const outputSchema: JsonSchema = {
  branches: { type: 'string', title: 'Branch results (array of {nodeId, output})', role: 'output' },
};

/** The "parallel.join" node type definition. */
export const parallelJoinNodeType: INodeTypeDefinition = {
  typeId: PARALLEL_JOIN_TYPE_ID,
  category: 'control',
  paletteGroup: 'Flow control',
  glyph: 'join',
  displayName: 'Parallel Join',
  subLabel: 'Waits for all branches',
  /** A join has no configuration - it waits for every incoming branch of its fork. */
  getPropertySchema: () => schema,
  /** Documents the merged branch results a join hands to the next node. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a join.
   *
   * Steps:
   * 1. Require 2+ incoming edges - a join of one branch waits for nothing.
   * 2. Require that at least one parallel.fork can reach it; otherwise it can never be released
   *    (the runner fails a join reached outside a fork).
   * 3. Warn when it has no outgoing edge (the run would end at the join).
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues: ValidationIssue[] = [];

    const incoming = incomingEdges(graph, node.nodeId);
    if (incoming.length < 2) {
      issues.push({
        severity: 'blocking',
        code: 'JOIN_NEEDS_INCOMING',
        message: `Join "${node.nodeId}" needs at least 2 incoming edges (it has ${incoming.length}) - it waits for all branches of a fork.`,
        nodeId: node.nodeId,
      });
    }

    const hasOwningFork = graph.nodes.some((n) => n.nodeType === PARALLEL_FORK_TYPE_ID && canReach(graph, n.nodeId, node.nodeId));
    if (!hasOwningFork) {
      issues.push({
        severity: 'blocking',
        code: 'JOIN_NO_FORK',
        message: `Join "${node.nodeId}" is not reachable from any Parallel Fork, so it could never be released.`,
        nodeId: node.nodeId,
      });
    }

    if (outgoingEdges(graph, node.nodeId).length === 0) {
      issues.push({ severity: 'warning', code: 'JOIN_NO_OUTGOING_EDGE', message: `Join "${node.nodeId}" has no outgoing edge - the run ends at the join.`, nodeId: node.nodeId });
    }

    return issues;
  },
};
