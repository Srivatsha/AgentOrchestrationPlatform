// File: waitTimerNodeType.ts
// The "wait.timer" node type: pauses the run for a fixed duration. At runtime the Agent Runner
// executes it with a Durable Task Framework durable timer (WorkflowOrchestration.ControlFlow.cs,
// ExecuteWaitAsync) - the run is dehydrated for the wait, so even a multi-day delay holds no thread
// and survives a restart. Property keys (Duration, Unit) and the 7-day ceiling mirror
// WaitNodeOptions.cs. Mapped to the canvas 'action' category: NodeShape renders by category only
// and 'control' means "terminal circle" there (and is what GraphValidator counts as a terminal).

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { outgoingEdges } from './graphQueries';
import { validateAgainstSchema } from './schemaValidation';

/** Must match ControlNodeTypes.Wait in the Agent Runner. */
export const WAIT_TIMER_TYPE_ID = 'wait.timer';

const UNIT_SECONDS: Readonly<Record<string, number>> = { seconds: 1, minutes: 60, hours: 3600, days: 86400 };

/** Longest wait the runner accepts (WaitNodeOptions.MaxDuration). */
export const MAX_WAIT_SECONDS = 7 * 86400;

const schema: JsonSchema = {
  Duration: { type: 'number', title: 'Duration', required: true, default: '5', role: 'config', description: 'How long to pause. Positive; at most 7 days in total.' },
  Unit: { type: 'enum', title: 'Unit', default: 'seconds', role: 'config', enumValues: ['seconds', 'minutes', 'hours', 'days'] },
};

/** Parses a wait's total seconds, or null when the Duration/Unit is unusable. */
export function waitSeconds(node: GraphNode): number | null {
  const amount = Number(node.properties['Duration']);
  const factor = UNIT_SECONDS[(node.properties['Unit'] ?? 'seconds').trim().toLowerCase() || 'seconds'];
  if (!Number.isFinite(amount) || amount <= 0 || factor === undefined) return null;
  return amount * factor;
}

/** The "wait.timer" node type definition. */
export const waitTimerNodeType: INodeTypeDefinition = {
  typeId: WAIT_TIMER_TYPE_ID,
  category: 'action',
  paletteGroup: 'Flow control',
  glyph: 'timer',
  displayName: 'Wait / Timer',
  subLabel: 'Durable delay',
  /** Exposes Duration/Unit to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /**
   * Validates a wait node.
   *
   * Steps:
   * 1. Generic schema check (Duration required, Unit in the allowed set).
   * 2. Duration must be a positive number and the total no longer than 7 days (the runner rejects
   *    anything else at execution time; catching it here avoids a run that fails after dispatch).
   * 3. A wait with no outgoing edge ends the run silently after the delay - warn, since it is
   *    almost always an unfinished graph.
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, WAIT_TIMER_TYPE_ID);

    const raw = node.properties['Duration'];
    if (raw !== undefined && raw.trim() !== '') {
      const seconds = waitSeconds(node);
      if (seconds === null) {
        issues.push({ severity: 'blocking', code: 'WAIT_DURATION_INVALID', message: `Wait node "${node.nodeId}" needs a positive numeric Duration and a valid Unit.`, nodeId: node.nodeId });
      } else if (seconds > MAX_WAIT_SECONDS) {
        issues.push({ severity: 'blocking', code: 'WAIT_DURATION_TOO_LONG', message: `Wait node "${node.nodeId}" waits longer than the 7-day maximum.`, nodeId: node.nodeId });
      }
    }

    if (outgoingEdges(graph, node.nodeId).length === 0) {
      issues.push({ severity: 'warning', code: 'WAIT_NO_OUTGOING_EDGE', message: `Wait node "${node.nodeId}" has no outgoing edge - the run ends after the delay.`, nodeId: node.nodeId });
    }

    return issues;
  },
};
