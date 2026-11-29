// File: harnessTurnNodeType.ts
// The "harness.turn" node type - a reasoning step through the real Agent Harness + LLM Gateway
// (AgentPlatform.AgentRunner's own harness.turn executor), matching atlas §02's "Validate"/
// "Fix / Transform" nodes and WorkflowReplayTests' identical NodeType string. Kept as its own file
// (rather than folded into toolkitHttpNodeType.ts) because it is a structurally different action -
// no outbound URL/connector at all, just a system-instructions prompt - and INodeTypeDefinition's
// own OCP intent is one file per node type, never a shared switch.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { CONTINUE_ON_FAILURE_SCHEMA, RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';
import { validateAgainstSchema } from './schemaValidation';

/** The real, replay-proven node type id. */
export const HARNESS_TURN_TYPE_ID = 'harness.turn';

const schema: JsonSchema = {
  SystemInstructions: {
    type: 'string',
    title: 'System instructions',
    required: true,
    role: 'config',
    description: 'The prompt the real Agent Harness + LLM Gateway executes for this turn - authored once at design time, not per-run data, so it is config rather than input.',
  },
  TaskInput: {
    type: 'string',
    title: 'Task input (optional)',
    role: 'input',
    bindable: true,
    description: "What the model is asked to work on. Empty means the previous node's output. Supports bindings such as {{nodes.fetch.output.body}}.",
  },
  ...RETRY_POLICY_SCHEMA,
  ...CONTINUE_ON_FAILURE_SCHEMA,
};

/** What a harness.turn node produces when it runs - authoring-time documentation only, see getOutputSchema's own doc comment on INodeTypeDefinition. */
const outputSchema: JsonSchema = {
  turnText: { type: 'string', title: 'Model reply', role: 'output' },
};

/** The "harness.turn" node type definition - a fixed schema, so it needs no catalog/parameters unlike toolkit.http. */
export const harnessTurnNodeType: INodeTypeDefinition = {
  typeId: HARNESS_TURN_TYPE_ID,
  category: 'action',
  displayName: 'Harness + LLM Turn',
  paletteGroup: 'Actions',
  subLabel: 'Agent Harness reasoning step',
  /** Exposes this type's fixed property schema (just SystemInstructions) to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /** Exposes the Reply this node type produces - see this method's own doc comment on INodeTypeDefinition for why this is authoring-time-only. */
  getOutputSchema: () => outputSchema,
  /** Delegates entirely to schemaValidation.ts's generic property-schema check - a harness.turn node has no graph-shape constraint of its own (unlike a decision's outgoing-edge rule or a terminal's no-outgoing-edge rule): it is an ordinary mid-graph action step, so a populated SystemInstructions field is the only thing that makes it valid. */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    return [...validateAgainstSchema(node, schema, HARNESS_TURN_TYPE_ID), ...validateRetryPolicy(node, HARNESS_TURN_TYPE_ID)];
  },
};
