// File: GraphSimulator.ts
// The real IGraphSimulator implementation - see IGraphSimulator.ts's own header for why this is
// Studio's own in-browser mock, never a network call to build-agent-toolkit's real/simulated
// connectors. Reuses validation/cycles.ts's findCycles to decide how a decision node inside a loop
// should branch during a dry run (loop a bounded number of times, then take the escape branch) -
// the same cycle-membership information the validator itself computes, rather than a second,
// divergent notion of "is this a loop" invented just for simulation.
//
// FLOW-CONTROL NODES (mirroring the Agent Runner's contract, WorkflowOrchestration.ControlFlow.cs):
//   * parallel.fork  - walks EVERY branch (a dry run has no real concurrency, so it walks them one
//     after another, labelling each step with its branch) until each reaches the join, then
//     releases the join once and continues. Branches that fail to converge fail the fork, which
//     follows its OnFailure edge, exactly as the runner does.
//   * wait.timer     - recorded as an instant success; it never actually waits.
//   * loop.foreach   - the real collection is unknown in a dry run, so the body is walked a small,
//     bounded number of mocked iterations (min(MaxItems, 3)), then the after-loop (Always) edge.
//   * workflow.call  - mocked with a summary naming the target; the called workflow is NOT run.
//   * agent.invoke   - mocked: a canned final answer, zero real tool calls, labelled simulated.
//   * notify.webhook - an ordinary action node: mocked, nothing is sent.
// All of them still count against the same total-step safety ceiling.

import type { INodeTypeDefinition } from '../nodeTypes/INodeTypeDefinition';
import { AGENT_INVOKE_TYPE_ID } from '../nodeTypes/agentInvokeNodeType';
import { FOR_EACH_TYPE_ID, FOR_EACH_DEFAULT_MAX_ITEMS, forEachMaxItems } from '../nodeTypes/forEachNodeType';
import { PARALLEL_FORK_TYPE_ID } from '../nodeTypes/parallelForkNodeType';
import { PARALLEL_JOIN_TYPE_ID } from '../nodeTypes/parallelJoinNodeType';
import type { NodeTypeRegistry } from '../nodeTypes/registry';
import { isTerminalDefinition } from '../nodeTypes/terminalNodeType';
import { SUB_WORKFLOW_TYPE_ID } from '../nodeTypes/subWorkflowNodeType';
import { WAIT_TIMER_TYPE_ID } from '../nodeTypes/waitTimerNodeType';
import { simulateBindings } from '../dataMapping/mockBindings';
import { getDeclaredIterationCap, type GraphEdge, type GraphNode, type WorkflowGraph } from '../types';
import { findCycles, type CycleComponent } from '../validation/cycles';
import type { IGraphSimulator, SimulationResult, SimulationStep } from './IGraphSimulator';

/** How many times a decision inside an UN-capped loop simulates "still failing" before the dry run forces the escape branch - purely a demo/dry-run bound, never written back onto the graph document. */
const DEFAULT_SIMULATED_LOOP_ITERATIONS = 3;

/** A hard ceiling on total simulated node executions, independent of any graph-declared cap - a defensive bound so a dry run can never hang the browser tab even if validation was bypassed. */
const SAFETY_CEILING_TOTAL_STEPS = 200;

/** How many mocked iterations a for-each body is walked in a dry run (further capped by the node's own MaxItems). */
export const SIMULATED_FOR_EACH_ITERATIONS = 3;

/** How a walk of (part of) the graph ended. 'stopped' = it halted BEFORE a stop node so the caller (a fork or for-each) can take over. */
type WalkEnd =
  | { readonly kind: 'terminal' }
  | { readonly kind: 'dead-end' }
  | { readonly kind: 'ceiling' }
  | { readonly kind: 'stopped'; readonly nodeId: string };

/** Which nodes a walk must stop before. */
interface Stops {
  readonly atJoin: boolean;
  readonly loopIds: ReadonlySet<string>;
}

/** Mutable state of one dry run, shared by every (possibly nested) walk. */
interface RunState {
  readonly graph: WorkflowGraph;
  readonly nodesById: ReadonlyMap<string, GraphNode>;
  readonly cycles: readonly CycleComponent[];
  readonly visitCounts: Map<string, number>;
  readonly steps: SimulationStep[];
}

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
   * 2. Walk from graph.startNodeId (see {@link walk}): mock-execute each node, record a
   *    SimulationStep, then pick the one outgoing edge whose condition matches the mocked outcome.
   *    Fork and for-each nodes recurse into nested walks for their branches / iterations.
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

    const state: RunState = { graph, nodesById, cycles: findCycles(graph), visitCounts: new Map(), steps: [] };
    const end = this.walk(state, graph.startNodeId, { atJoin: false, loopIds: new Set() }, undefined);

    const haltedReason: SimulationResult['haltedReason'] =
      end.kind === 'terminal' ? 'reached-terminal' : end.kind === 'ceiling' ? 'safety-ceiling-exceeded' : 'dead-end';

    const steps = state.steps;
    return { steps, finalNodeId: steps.length > 0 ? steps[steps.length - 1].nodeId : null, haltedReason };
  }

  /** Records one executed node and bumps its visit counter; returns the visit number used. */
  private record(state: RunState, node: GraphNode, matched: boolean, summary: string, branch: string | undefined): void {
    const visitNumber = state.visitCounts.get(node.nodeId) ?? 1;
    const bindings = simulateBindings(state.graph, this.nodeTypes, node);
    state.steps.push({
      nodeId: node.nodeId,
      nodeType: node.nodeType,
      visitNumber,
      outcome: matched ? 'succeeded' : 'failed',
      summary,
      ...(branch ? { branch } : {}),
      ...(bindings.length > 0 ? { bindings } : {}),
    });
  }

  /** Increments and returns a node's visit counter. */
  private visit(state: RunState, node: GraphNode): number {
    const visitNumber = (state.visitCounts.get(node.nodeId) ?? 0) + 1;
    state.visitCounts.set(node.nodeId, visitNumber);
    return visitNumber;
  }

  /**
   * Walks from `startId` until the walk ends (terminal / dead end / ceiling) or is about to enter a
   * stop node.
   *
   * Steps (per node):
   * 1. Halt with 'ceiling' if the total-step bound is reached; with 'stopped' if the node is a stop
   *    node (a join while inside a fork branch, or the owning for-each node while inside its body).
   * 2. Fork / for-each: delegate to their dedicated simulation, which recurses into this method.
   * 3. A join reached with no fork around it is a failed step (the runner fails it too).
   * 4. Otherwise mock-execute the node, record it, and follow the edge matching its outcome.
   */
  private walk(state: RunState, startId: string, stops: Stops, branch: string | undefined): WalkEnd {
    let currentId = startId;

    for (;;) {
      if (state.steps.length >= SAFETY_CEILING_TOTAL_STEPS) {
        return { kind: 'ceiling' };
      }

      const node = state.nodesById.get(currentId);
      if (!node) {
        return { kind: 'dead-end' };
      }

      if ((stops.atJoin && node.nodeType === PARALLEL_JOIN_TYPE_ID) || stops.loopIds.has(node.nodeId)) {
        return { kind: 'stopped', nodeId: node.nodeId };
      }

      const outgoing = state.graph.edges.filter((e) => e.fromNodeId === node.nodeId);
      this.visit(state, node);

      if (node.nodeType === PARALLEL_FORK_TYPE_ID) {
        const result = this.simulateFork(state, node, outgoing, stops, branch);
        if ('end' in result) return result.end;
        currentId = result.nextId;
        continue;
      }

      if (node.nodeType === FOR_EACH_TYPE_ID) {
        const result = this.simulateForEach(state, node, outgoing, stops, branch);
        if ('end' in result) return result.end;
        currentId = result.nextId;
        continue;
      }

      if (node.nodeType === PARALLEL_JOIN_TYPE_ID) {
        this.record(state, node, false, `Join "${node.nodeId}" was reached without a Parallel Fork around it - a real run fails here.`, branch);
        const failureEdge = pickEdge(outgoing, false);
        if (!failureEdge) return { kind: 'dead-end' };
        currentId = failureEdge.toNodeId;
        continue;
      }

      const definition = this.nodeTypes.get(node.nodeType);
      const { matched, summary } = simulateNodeOutcome(node, definition, state.visitCounts.get(node.nodeId) ?? 1, state.cycles);
      this.record(state, node, matched, summary, branch);

      const isStartActingAsEntryPoint = node.nodeId === state.graph.startNodeId && outgoing.length > 0;
      if (isTerminalDefinition(definition) && !isStartActingAsEntryPoint) {
        return { kind: 'terminal' };
      }

      const nextEdge = pickEdge(outgoing, matched);
      if (!nextEdge) {
        return { kind: 'dead-end' };
      }
      currentId = nextEdge.toNodeId;
    }
  }

  /**
   * Simulates a parallel.fork: walks every branch to the join, then continues past the join.
   *
   * Steps:
   * 1. Branches are the non-OnFailure outgoing edges; fewer than 2 fails the fork.
   * 2. Record the fork, then walk each branch (stopping before the join), labelled "branch n".
   * 3. All branches must arrive at the same join; otherwise the fork fails (recorded as a second,
   *    failed step for the fork) and follows its OnFailure edge.
   * 4. On success record the join once (its visit counter bumped) and continue along its edges.
   *    If NO branch reached a join (they all ran to their own ends) the whole walk ends there.
   */
  private simulateFork(
    state: RunState,
    node: GraphNode,
    outgoing: readonly GraphEdge[],
    stops: Stops,
    branch: string | undefined,
  ): { nextId: string } | { end: WalkEnd } {
    /** Fails the fork the way the Runner does: along its OnFailure edge if it has one, otherwise ending the walk. */
    const failFork = (reason: string): { nextId: string } | { end: WalkEnd } => {
      this.record(state, node, false, reason, branch);
      const failureEdge = outgoing.find((e) => e.conditionType === 'OnFailure');
      return failureEdge ? { nextId: failureEdge.toNodeId } : { end: { kind: 'dead-end' } };
    };

    const branches = outgoing.filter((e) => e.conditionType !== 'OnFailure');
    if (branches.length < 2) {
      return failFork(`Fork "${node.nodeId}" needs at least 2 branches but has ${branches.length}.`);
    }

    this.record(
      state,
      node,
      true,
      `Fork "${node.nodeId}" starts ${branches.length} branches. A real run executes them concurrently; this dry run walks them one after another.`,
      branch,
    );

    const ends: WalkEnd[] = [];
    for (let i = 0; i < branches.length; i++) {
      const end = this.walk(state, branches[i].toNodeId, { atJoin: true, loopIds: stops.loopIds }, `branch ${i + 1}`);
      if (end.kind === 'ceiling') return { end };
      ends.push(end);
    }

    const arrivedAt = new Set<string>();
    let arrivedCount = 0;
    const problems: string[] = [];
    ends.forEach((end, i) => {
      if (end.kind === 'stopped') {
        if (state.nodesById.get(end.nodeId)?.nodeType === PARALLEL_JOIN_TYPE_ID) {
          arrivedAt.add(end.nodeId);
          arrivedCount++;
        } else {
          problems.push(`branch ${i + 1} looped back to "${end.nodeId}" instead of reaching a join`);
        }
      }
    });
    if (arrivedAt.size > 1) problems.push(`branches converge on different joins (${[...arrivedAt].sort().join(', ')})`);
    if (arrivedCount > 0 && arrivedCount < ends.length) problems.push('some branches ended without reaching the join');

    if (problems.length > 0) {
      return failFork(`Fork "${node.nodeId}" failed: ${problems.join('; ')}.`);
    }

    if (arrivedCount === 0) {
      return { end: { kind: ends.every((e) => e.kind === 'terminal') ? 'terminal' : 'dead-end' } };
    }

    const join = state.nodesById.get([...arrivedAt][0])!;
    this.visit(state, join);
    this.record(state, join, true, `Join "${join.nodeId}": all ${ends.length} branches arrived; continuing once.`, branch);

    const next = pickEdge(state.graph.edges.filter((e) => e.fromNodeId === join.nodeId), true);
    return next ? { nextId: next.toNodeId } : { end: { kind: 'dead-end' } };
  }

  /**
   * Simulates a loop.foreach with a bounded number of mocked iterations.
   *
   * Steps:
   * 1. The body entry is the node's OnSuccess edge; without one the loop fails.
   * 2. Record the node once with a summary explaining the collection is mocked.
   * 3. Walk the body min(MaxItems, 3) times, labelled "iteration i/n", stopping when it loops back
   *    to this node (a body that ends at a terminal also just ends that iteration, like the runner).
   * 4. Continue along the after-loop edge (any edge except the body edge); a body that dead-ends or
   *    escapes fails the loop and follows OnFailure.
   */
  private simulateForEach(
    state: RunState,
    node: GraphNode,
    outgoing: readonly GraphEdge[],
    stops: Stops,
    branch: string | undefined,
  ): { nextId: string } | { end: WalkEnd } {
    /** Fails the for-each the way the Runner does: along its OnFailure edge if it has one, otherwise ending the walk. */
    const failLoop = (reason: string): { nextId: string } | { end: WalkEnd } => {
      this.record(state, node, false, reason, branch);
      const failureEdge = outgoing.find((e) => e.conditionType === 'OnFailure');
      return failureEdge ? { nextId: failureEdge.toNodeId } : { end: { kind: 'dead-end' } };
    };

    const bodyEdge = outgoing.find((e) => e.conditionType === 'OnSuccess');
    if (!bodyEdge) {
      return failLoop(`For-each "${node.nodeId}" has no loop body (an OnSuccess edge).`);
    }

    const maxItems = forEachMaxItems(node) ?? FOR_EACH_DEFAULT_MAX_ITEMS;
    const iterations = Math.min(maxItems, SIMULATED_FOR_EACH_ITERATIONS);
    this.record(
      state,
      node,
      true,
      `For-each "${node.nodeId}": the real collection is not available in a dry run, so ${iterations} mocked iteration(s) are simulated (a real run iterates every item, up to MaxItems ${maxItems}).`,
      branch,
    );

    const bodyStops: Stops = { atJoin: true, loopIds: new Set([...stops.loopIds, node.nodeId]) };
    for (let i = 1; i <= iterations; i++) {
      const end = this.walk(state, bodyEdge.toNodeId, bodyStops, `iteration ${i}/${iterations}`);
      if (end.kind === 'ceiling') return { end };
      const iterationEnded = end.kind === 'terminal' || (end.kind === 'stopped' && end.nodeId === node.nodeId);
      if (!iterationEnded) {
        return failLoop(`For-each "${node.nodeId}" iteration ${i}/${iterations} did not loop back to the for-each node.`);
      }
    }

    // Strictly the Always edge, as in the runner: falling back to "any other edge" could send a
    // successful loop down its OnFailure route.
    const next = outgoing.find((e) => e !== bodyEdge && e.conditionType === 'Always');
    return next ? { nextId: next.toNodeId } : { end: { kind: 'dead-end' } };
  }
}

/**
 * Mock-executes one node and reports whether it "matched"/succeeded (true) or
 * "did not match"/failed (false) - the signal pickEdge uses to choose the next edge.
 *
 * Steps:
 * 1. Action (toolkit.http/harness.turn/notify.webhook), flow-control (wait.timer, workflow.call)
 *    and human (approval.human) nodes always report success in a dry run - there is no real target
 *    system, timer, called workflow or approver to consult. A few get a type-specific summary so
 *    the trace says exactly what was skipped.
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
    return { matched: true, summary: summarizeNonDecision(node, definition) };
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

/** The trace summary for every non-decision node, specialised for the flow-control and notification types. */
function summarizeNonDecision(node: GraphNode, definition: INodeTypeDefinition | undefined): string {
  switch (node.nodeType) {
    case WAIT_TIMER_TYPE_ID: {
      const amount = node.properties['Duration'] ?? '?';
      const unit = node.properties['Unit'] ?? 'seconds';
      return `Wait "${node.nodeId}" simulated instantly: a real run pauses ${amount} ${unit} on a durable timer; the dry run does not wait.`;
    }
    case SUB_WORKFLOW_TYPE_ID:
      return `Call-workflow "${node.nodeId}" mocked: a real run starts the promoted version of workflow ${node.properties['TargetWorkflowId'] ?? '(no target set)'} and waits for its result; the called workflow is not executed in a dry run.`;
    case AGENT_INVOKE_TYPE_ID:
      return `Agent "${node.nodeId}" simulated: a real run executes the pinned agent version ${node.properties['AgentVersionId'] ?? '(none pinned)'} with its allow-listed tools. This dry run returns a canned final answer with 0 real tool calls; no model or tool was called.`;
    case 'tool.run':
      return `Run tool "${node.nodeId}" mocked: a real run executes the pinned tool version ${node.properties['ToolVersionId'] ?? '(none pinned)'} directly, with no model, through the governed tool path. This dry run calls no tool and returns no records.`;
    case 'file.read_table':
      return `Read table "${node.nodeId}" mocked: a real run reads the CSV or Excel file named by its File setting into rows (the file must belong to the run). This dry run reads no file and returns no rows.`;
    case 'notify.webhook':
      return `Notify "${node.nodeId}" mocked: a real run POSTs the message to the webhook; nothing was sent.`;
    default: {
      const label = definition?.displayName ?? node.nodeType;
      return `${label} "${node.nodeId}" simulated OK (mocked - no real connector/LLM/approver was called).`;
    }
  }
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
