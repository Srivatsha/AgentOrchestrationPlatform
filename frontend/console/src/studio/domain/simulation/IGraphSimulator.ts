// File: IGraphSimulator.ts
// The TypeScript realization of component-technical-specification.md §2's "IGraphSimulator (dry-
// run against mocked tools)" - kept separate from IGraphValidator per that section's own ISP
// bullet. Scope note (recorded here since it is a judgment call, not something the spec or this
// chunk's dispatch brief pins down exactly): this chunk's own Do-not list forbids calling
// build-agent-toolkit's real connectors during simulation, and no API surface was authorized
// beyond GET /api/v1/connector-catalog - there is no sanctioned network path from a browser to the
// Agent Toolkit's own server-side SimulatedHttpApiConnector/fakes. This simulator is therefore
// Studio's OWN in-browser mock executors (one per node category, see GraphSimulator.ts), never a
// real connector and never a network call - which still satisfies the spec's actual requirement
// ("Simulation mode executes against mocked IToolConnector implementations, never real
// connectors") within this chunk's own boundary.

import type { SimulatedBinding } from '../dataMapping/mockBindings';
import type { WorkflowGraph } from '../types';

/** One node's simulated execution outcome, recorded in order for the SimulationPanel's step trace. */
export interface SimulationStep {
  readonly nodeId: string;
  readonly nodeType: string;
  readonly visitNumber: number;
  readonly outcome: 'succeeded' | 'failed';
  readonly summary: string;
  /**
   * Set for a step executed inside a parallel branch or a for-each iteration (e.g. "branch 2",
   * "iteration 3/3"), so the step trace shows which concurrent path or loop pass produced it.
   * Absent for ordinary sequential steps.
   */
  readonly branch?: string;
  /**
   * Present when the node has data bindings: each bound property with its references replaced by
   * clearly labelled MOCK placeholders (a dry run has no real values), or flagged unresolved when the
   * Agent Runner would fail the node. Never real data.
   */
  readonly bindings?: readonly SimulatedBinding[];
}

/** The full result of one dry run. */
export interface SimulationResult {
  readonly steps: readonly SimulationStep[];
  readonly finalNodeId: string | null;
  readonly haltedReason: 'reached-terminal' | 'safety-ceiling-exceeded' | 'dead-end' | 'invalid-start';
}

/** Dry-runs a graph against mocked node executors, never a real connector. */
export interface IGraphSimulator {
  run(graph: WorkflowGraph): SimulationResult;
}
