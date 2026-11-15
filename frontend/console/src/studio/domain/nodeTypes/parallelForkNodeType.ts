// File: parallelForkNodeType.ts
// The "parallel.fork" node type: fans out to ALL of its outgoing branches at once. At runtime the
// Agent Runner walks every branch concurrently with DTF fan-out/fan-in (Task.WhenAll over each
// branch's walk) until each reaches a parallel.join; see the SEMANTICS block at the top of
// WorkflowOrchestration.ControlFlow.cs. The rules this validator enforces mirror that contract:
//   * BRANCHES are the fork's outgoing edges that are not OnFailure (2..20 of them).
//   * An OnFailure edge from the fork is the fork-level failure route. Failure policy: every branch
//     is allowed to finish (activities cannot be cancelled); if any branch failed, the fork fails as
//     a whole and follows that OnFailure edge, or ends the run Failed if there is none.
//   * Within a branch, an edge with condition Always carries on even after a failed node (the same
//     "regardless" meaning it has everywhere); use OnSuccess edges for a failure to fail the branch.
//   * LIMITATION: approval.human nodes cannot run in parallel branches (concurrent waits on one
//     run's single approval event are indistinguishable); the runner fails the second one fast.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { forkBranchEdges } from './graphQueries';

/** Must match ControlNodeTypes.Fork in the Agent Runner. */
export const PARALLEL_FORK_TYPE_ID = 'parallel.fork';

/** Most branches one fork may fan out to (WorkflowOrchestration.MaxForkBranches). */
export const MAX_FORK_BRANCHES = 20;

const schema: JsonSchema = {};

/** The "parallel.fork" node type definition. */
export const parallelForkNodeType: INodeTypeDefinition = {
  typeId: PARALLEL_FORK_TYPE_ID,
  category: 'control',
  paletteGroup: 'Flow control',
  glyph: 'fork',
  displayName: 'Parallel Fork',
  subLabel: 'Runs all branches at once',
  /** A fork has no configuration - its behaviour is entirely its outgoing edges. */
  getPropertySchema: () => schema,
  /**
   * Validates a fork against the runtime contract above.
   *
   * Steps:
   * 1. Require 2..20 branch edges (non-OnFailure outgoing edges) - one branch is just a sequence.
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues: ValidationIssue[] = [];
    const branches = forkBranchEdges(graph, node.nodeId);

    if (branches.length < 2) {
      issues.push({
        severity: 'blocking',
        code: 'FORK_NEEDS_BRANCHES',
        message: `Fork "${node.nodeId}" needs at least 2 outgoing branches (it has ${branches.length}); a fork with one branch is just a sequence.`,
        nodeId: node.nodeId,
      });
    } else if (branches.length > MAX_FORK_BRANCHES) {
      issues.push({
        severity: 'blocking',
        code: 'FORK_TOO_MANY_BRANCHES',
        message: `Fork "${node.nodeId}" has ${branches.length} branches; the maximum is ${MAX_FORK_BRANCHES}.`,
        nodeId: node.nodeId,
      });
    }

    return issues;
  },
};
