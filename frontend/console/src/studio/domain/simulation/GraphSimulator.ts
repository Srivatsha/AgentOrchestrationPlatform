// File: GraphSimulator.ts
// The real IGraphSimulator implementation - see IGraphSimulator.ts's own header for why this is
// Studio's own in-browser mock, never a network call to build-agent-toolkit's real/simulated
// connectors. Reuses validation/cycles.ts's findCycles to decide how a decision node inside a loop
// should branch during a dry run (loop a bounded number of times, then take the escape branch) -
// the same cycle-membership information the validator itself computes, rather than a second,
// divergent notion of "is this a loop" invented just for simulation.

import type { INodeTypeDefinition } from '../nodeTypes/INodeTypeDefinition';
import type { NodeTypeRegistry } from '../nodeTypes/registry';
import { getDeclaredIterationCap, type GraphEdge, type GraphNode, type WorkflowGraph } from '../types';
import { findCycles, type CycleComponent } from '../validation/cycles';
import type { IGraphSimulator, SimulationResult, SimulationStep } from './IGraphSimulator';

/** How many times a decision inside an UN-capped loop simulates "still failing" before the dry run forces the escape branch - purely a demo/dry-run bound, never written back onto the graph document. */
const DEFAULT_SIMULATED_LOOP_ITERATIONS = 3;

/** A hard ceiling on total simulated node executions, independent of any graph-declared cap - a defensive bound so a dry run can never hang the browser tab even if validation was bypassed. */
const SAFETY_CEILING_TOTAL_STEPS = 200;

/** The real, registry-driven IGraphSimulator. */
export class GraphSimulator implements IGraphSimulator {
  /** The node type registry this simulator reads node categories/definitions from - injected, same rationale as GraphValidator's own field. */
  private readonly nodeTypes: NodeTypeRegistry;

  constructor(nodeTypes: NodeTypeRegistry) {
    this.nodeTypes = nodeTypes;
  }

  /**
   * Dry-runs a graph from its start node, using mocked per-category outcomes - never a real
   * connector call.
   *
   * Steps:
   * 1. Precompute cycle membership (findCycles) once, so every decision node's branch choice
   *    during the walk can check "am I inside a loop" in O(1).
   * 2. Starting at graph.startNodeId, repeatedly: mock-execute the current node (per its
   *    category), record a SimulationStep, then pick the one outgoing edge whose condition
   *    matches the mocked outcome.
   * 3. Stop when: a terminal-category node is reached (haltedReason "reached-terminal"), no
   *    matching outgoing edge exists (haltedReason "dead-end" - a validation gap the validator
   *    itself should have already caught, but the simulator must never throw), or the safety
   *    ceiling is hit (haltedReason "safety-ceiling-exceeded" - proves even a validation-bypassed
   *    unbounded cycle cannot hang this dry run).
   *
   *    EXCEPTION (added 2026-11-01, fixing a real reported bug - see terminalNodeType.ts's matching
   *    exemption for the full why): when the CURRENT node is graph.startNodeId itself and it has a
   *    real outgoing edge, this step does NOT halt - it continues to the edge-picking logic like any
   *    other node, since that combination means this terminal-typed node is playing the role of the
   *    graph's entry point, not its end. A start node with zero outgoing edges (the untouched
   *    default "Start / End" placeholder) still halts immediately as "reached-terminal", exactly as
   *    before - this exception changes nothing about that trivial, intentional case.
   */
  run(graph: WorkflowGraph): SimulationResult {
    const nodesById = new Map(graph.nodes.map((n) => [n.nodeId, n]));
    if (!nodesById.has(graph.startNodeId)) {
      return { steps: [], finalNodeId: null, haltedReason: 'invalid-start' };
    }

    const cycles = findCycles(graph);
    const visitCounts = new Map<string, number>();
    const steps: SimulationStep[] = [];

    let currentId: string | null = graph.startNodeId;
    let haltedReason: SimulationResult['haltedReason'] = 'dead-end';

    while (currentId !== null && steps.length < SAFETY_CEILING_TOTAL_STEPS) {
      const node = nodesById.get(currentId);
      if (!node) {
        haltedReason = 'dead-end';
        break;
      }

      const visitNumber = (visitCounts.get(node.nodeId) ?? 0) + 1;
      visitCounts.set(node.nodeId, visitNumber);

      const definition = this.nodeTypes.get(node.nodeType);
      const { matched, summary } = simulateNodeOutcome(node, definition, visitNumber, cycles);
      steps.push({ nodeId: node.nodeId, nodeType: node.nodeType, visitNumber, outcome: matched ? 'succeeded' : 'failed', summary });

      const outgoing = graph.edges.filter((e) => e.fromNodeId === node.nodeId);
      const isStartActingAsEntryPoint = node.nodeId === graph.startNodeId && outgoing.length > 0;

      if (definition?.category === 'control' && !isStartActingAsEntryPoint) {
        haltedReason = 'reached-terminal';
        currentId = null;
        break;
      }

      const nextEdge = pickEdge(outgoing, matched);
      if (!nextEdge) {
        haltedReason = 'dead-end';
        currentId = null;
        break;
      }
      currentId = nextEdge.toNodeId;
      haltedReason = 'safety-ceiling-exceeded'; // overwritten on the next loop iteration unless this was the last one
    }

    if (steps.length >= SAFETY_CEILING_TOTAL_STEPS) {
      haltedReason = 'safety-ceiling-exceeded';
    }

    return { steps, finalNodeId: steps.length > 0 ? steps[steps.length - 1].nodeId : null, haltedReason };
  }
}

/**
 * Mock-executes one node and reports whether it "matched"/succeeded (true) or
 * "did not match"/failed (false) - the signal pickEdge uses to choose the next edge.
 *
 * Steps:
 * 1. Action (toolkit.http/harness.turn) and human (approval.human) nodes always report success in
 *    a dry run - there is no real target system or real approver to consult.
 * 2. A decision node's branch is derived structurally, from the SAME cycle-membership information
 *    the validator computed (never a second notion of "is this a loop"): if the decision is a
 *    member of a detected cycle, simulate "still failing" (not matched) for one fewer than its
 *    declared/default iteration cap, then force "matched" so the dry run visibly terminates the
 *    loop - proving the loop-back edge actually executes more than once, then exits. A decision
 *    OUTSIDE any cycle defaults to "matched" on its first visit (the happy-path branch), since a
 *    dry run with no real input data has no other principled way to decide a one-shot branch.
 */
function simulateNodeOutcome(
  node: GraphNode,
  definition: INodeTypeDefinition | undefined,
  visitNumber: number,
  cycles: readonly CycleComponent[],
): { matched: boolean; summary: string } {
  if (definition?.category !== 'decision') {
    const label = definition?.displayName ?? node.nodeType;
    return { matched: true, summary: `${label} "${node.nodeId}" simulated OK (mocked - no real connector/LLM/approver was called).` };
  }

  const owningCycle = cycles.find((cycle) => cycle.has(node.nodeId));
  if (!owningCycle) {
    return { matched: true, summary: `Decision "${node.nodeId}" simulated as matched on its first visit (no loop to iterate).` };
  }

  const cap = getDeclaredIterationCap(node) ?? DEFAULT_SIMULATED_LOOP_ITERATIONS;
  const matched = visitNumber >= cap;
  return {
    matched,
    summary: matched
      ? `Decision "${node.nodeId}" simulated as matched on visit #${visitNumber} (cap ${cap}) - exiting the loop.`
      : `Decision "${node.nodeId}" simulated as not-matched on visit #${visitNumber} (cap ${cap}) - looping back.`,
  };
}

/**
 * Picks the one outgoing edge matching a mocked outcome.
 *
 * Steps:
 * 1. If the outcome matched, prefer an "OnSuccess" edge, then an "Always" edge.
 * 2. If it did not match, prefer an "OnFailure" edge, then an "Always" edge.
 * 3. If neither preference exists, fall back to whatever single edge is present (a node with
 *    exactly one outgoing edge of the "wrong" condition still has somewhere to go in a dry run);
 *    return undefined only when there is truly no outgoing edge at all.
 */
function pickEdge(outgoing: readonly GraphEdge[], matched: boolean): GraphEdge | undefined {
  const preferredFirst = matched ? 'OnSuccess' : 'OnFailure';
  return (
    outgoing.find((e) => e.conditionType === preferredFirst) ??
    outgoing.find((e) => e.conditionType === 'Always') ??
    outgoing[0]
  );
}
