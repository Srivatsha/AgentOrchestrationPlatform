// File: GraphValidator.ts
// The real IGraphValidator implementation - the five Steps from component-technical-
// specification.md §2's own contract comment, implemented in order. Step 3 (cycle exit
// conditions) delegates to cycleExitRule.ts's binding interpretation rather than the literal spec
// wording - see that file's own header for the full rationale this chunk's dispatch brief required
// recording here. This class takes the node type registry as a constructor parameter (never a
// module-level singleton) so a test can supply a minimal fake registry without needing the real
// connector catalog to have loaded.

import type { NodeValidationContext } from '../nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../nodeTypes/registry';
import type { ValidationIssue, WorkflowGraph } from '../types';
import { isTerminalDefinition } from '../nodeTypes/terminalNodeType';
import { validateGraphBindings } from '../dataMapping/validateBindings';
import { checkCycleHasExit } from './cycleExitRule';
import { contractWarnings } from './contractWarnings';
import { capabilityLinkWarnings } from './capabilityLinks';
import { loopFrameWarnings } from '../loops/loopWarnings';
import { findCycles } from './cycles';
import type { IGraphValidator } from './IGraphValidator';

/** The real, registry-driven IGraphValidator. */
export class GraphValidator implements IGraphValidator {
  /** The node type registry this validator delegates node-level checks to (Step 5) - injected, never a module-level singleton, so a test can supply a minimal fake registry without the real connector catalog having loaded. */
  private readonly nodeTypes: NodeTypeRegistry;

  /** Cross-cutting facts (e.g. the current workflow id) forwarded to each node type's validate() - optional; absent means checks that need them are skipped. */
  private readonly context?: NodeValidationContext;

  constructor(nodeTypes: NodeTypeRegistry, context?: NodeValidationContext) {
    this.nodeTypes = nodeTypes;
    this.context = context;
  }

  /**
   * Validates a graph document, per component-technical-specification.md §2's IGraphValidator
   * Steps.
   *
   * Steps:
   * 1. Confirm startNodeId references exactly one real node ("exactly one Start node" - Start is
   *    not a separate node TYPE in this graph model, it is an attribute of whichever node
   *    startNodeId points to, matching the real SaveDraftHttpRequest wire shape exactly).
   * 2. Confirm every node is reachable from the start node via a forward BFS over edges (no
   *    orphaned islands); confirm every edge references two real nodes along the way (a dangling
   *    edge is reported once, not once per missing endpoint).
   * 3. Confirm at least one reachable "terminal"-category node exists.
   * 4. For every cycle Tarjan's algorithm finds, apply the binding exit-condition rule
   *    (cycleExitRule.ts) - BLOCKING, never a soft warning, per this chunk's own Scope/Do-not.
   * 5. Delegate node-level checks to each node's own INodeTypeDefinition.validate (an unknown
   *    nodeType - not in the registry - is itself a blocking issue, reported once per node,
   *    rather than silently skipping that node's checks).
   * 5c. Add the agent-contract warnings (type mismatch, needs_review unhandled); they never block.
   * 5d. Add the For Each frame warnings (empty frame, a step leaving the loop, Max items below what the previous step returns); they never block.
   * 6. Aggregate and return every ValidationIssue found, in deterministic (node/edge declaration)
   *    order, so golden-file tests get a stable result to assert against.
   */
  validate(graph: WorkflowGraph): ValidationIssue[] {
    const issues: ValidationIssue[] = [];
    const nodeIds = new Set(graph.nodes.map((n) => n.nodeId));

    // Step 1
    if (!nodeIds.has(graph.startNodeId)) {
      issues.push({
        severity: 'blocking',
        code: 'NO_START_NODE',
        message: `startNodeId "${graph.startNodeId}" does not reference any node in the graph.`,
      });
    }

    // Step 2: dangling edges, then reachability.
    for (const edge of graph.edges) {
      if (!nodeIds.has(edge.fromNodeId) || !nodeIds.has(edge.toNodeId)) {
        issues.push({
          severity: 'blocking',
          code: 'DANGLING_EDGE',
          message: `Edge "${edge.edgeId}" references a node that does not exist (${edge.fromNodeId} -> ${edge.toNodeId}).`,
          edgeId: edge.edgeId,
        });
      }
    }

    const reachable = computeReachableSet(graph);
    for (const node of graph.nodes) {
      if (!reachable.has(node.nodeId)) {
        issues.push({
          severity: 'blocking',
          code: 'UNREACHABLE_NODE',
          message: `Node "${node.nodeId}" is not reachable from the start node.`,
          nodeId: node.nodeId,
        });
      }
    }

    // Step 3
    const hasReachableTerminal = graph.nodes.some(
      (node) => reachable.has(node.nodeId) && isTerminalDefinition(this.nodeTypes.get(node.nodeType)),
    );
    if (!hasReachableTerminal) {
      issues.push({
        severity: 'blocking',
        code: 'NO_TERMINAL_NODE',
        message: 'No reachable terminal node exists - a run could never reach a defined end state.',
      });
    }

    // Step 4
    for (const cycle of findCycles(graph)) {
      issues.push(...checkCycleHasExit(cycle, graph));
    }

    // Step 5
    for (const node of graph.nodes) {
      const definition = this.nodeTypes.get(node.nodeType);
      if (!definition) {
        issues.push({
          severity: 'blocking',
          code: 'UNKNOWN_NODE_TYPE',
          message: `Node "${node.nodeId}" has unregistered nodeType "${node.nodeType}".`,
          nodeId: node.nodeId,
        });
        continue;
      }
      issues.push(...definition.validate(node, graph, this.context));
    }

    // Step 5b: data-flow bindings ({{nodes.x.output.y}}, {{input.z}}, ...) - reachability, unknown nodes/fields, misuse.
    issues.push(...validateGraphBindings(graph, this.nodeTypes));

    // Step 5c: typed agent contracts - type-mismatch and needs_review-unhandled warnings (never blocking).
    issues.push(...contractWarnings(graph, this.context?.agentContracts));

    // Step 5c2: an agent step whose pinned version uses a connection this project has no approved link to - a warning, never blocking (capabilityLinks.ts).
    issues.push(...capabilityLinkWarnings(graph, this.context?.capabilityUse));

    // Step 5d: For Each frame warnings - plain-language, never blocking (loops/loopWarnings.ts).
    issues.push(...loopFrameWarnings(graph));

    return issues;
  }
}

/** Computes every node id reachable from graph.startNodeId via a forward BFS over edges. */
function computeReachableSet(graph: WorkflowGraph): ReadonlySet<string> {
  const adjacency = new Map<string, string[]>();
  for (const node of graph.nodes) {
    adjacency.set(node.nodeId, []);
  }
  for (const edge of graph.edges) {
    adjacency.get(edge.fromNodeId)?.push(edge.toNodeId);
  }

  const visited = new Set<string>();
  const queue: string[] = graph.nodes.some((n) => n.nodeId === graph.startNodeId) ? [graph.startNodeId] : [];

  while (queue.length > 0) {
    const current = queue.shift()!;
    if (visited.has(current)) {
      continue;
    }
    visited.add(current);
    for (const next of adjacency.get(current) ?? []) {
      if (!visited.has(next)) {
        queue.push(next);
      }
    }
  }

  return visited;
}
