// File: queueStepNodeTypes.ts
// The "queue.add_item" ("Add to queue") and "queue.read_items" ("Read queue items") node types of queue dispatch (build-queue-dispatch, queue step 13).
// Backend only for now: the Studio editors for these steps wait for the owner's mockup (a later dispatch). These definitions exist because the parity test requires Studio to
// know every node type the server describes. Every property is flagged `editableInStudio: false` in the server descriptors, so the schemas here hold only the retry keys the
// descriptors say the steps support, and validate() reports one blocking issue so a step placed on the canvas cannot be published from Studio until its editor lands.
// Type ids match the Agent Runner executors' NodeType constants.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { RETRY_POLICY_SCHEMA } from './retryPolicy';

/** Must match the Agent Runner's queue.add_item executor node type. */
export const QUEUE_ADD_TYPE_ID = 'queue.add_item';

/** Must match the Agent Runner's queue.read_items executor node type. */
export const QUEUE_READ_TYPE_ID = 'queue.read_items';

const schema: JsonSchema = { ...RETRY_POLICY_SCHEMA };

/**
 * Builds the one blocking issue every queue step carries until its Studio editor exists.
 * @param node The node.
 * @returns A single-item list.
 */
function notEditableYet(node: GraphNode): ValidationIssue[] {
  return [
    {
      severity: 'blocking',
      code: 'QUEUE_STEP_NOT_EDITABLE_YET',
      message: `"${node.nodeId}" is a queue step, which Workflow Studio cannot set up yet.`,
      nodeId: node.nodeId,
    },
  ];
}

/** The "Add to queue" node type definition. */
export const queueAddNodeType: INodeTypeDefinition = {
  typeId: QUEUE_ADD_TYPE_ID,
  category: 'action',
  displayName: 'Add to queue',
  paletteGroup: 'Actions',
  /** Exposes the retry keys only; the step's own properties have no Studio editor yet. */
  getPropertySchema: () => schema,
  /** The output names the Agent Runner emits. */
  getOutputSchema: (): JsonSchema => ({
    itemId: { type: 'string', title: 'Item id', role: 'output' },
    duplicate: { type: 'boolean', title: 'Duplicate (an exact replay; nothing was added again)', role: 'output' },
    queueId: { type: 'string', title: 'Queue id', role: 'output' },
    batchId: { type: 'string', title: 'Batch id', role: 'output' },
    reference: { type: 'string', title: 'Reference', role: 'output' },
  }),
  /**
   * Reports that the step cannot be set up in Studio yet.
   * @param node The node.
   * @param _graph The graph (unused).
   * @returns One blocking issue.
   */
  validate: (node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] => notEditableYet(node),
};

/** The "Read queue items" node type definition. */
export const queueReadNodeType: INodeTypeDefinition = {
  typeId: QUEUE_READ_TYPE_ID,
  category: 'action',
  displayName: 'Read queue items',
  paletteGroup: 'Actions',
  /** Exposes the retry keys only; the step's own properties have no Studio editor yet. */
  getPropertySchema: () => schema,
  /** The output names the Agent Runner emits. */
  getOutputSchema: (): JsonSchema => ({
    items: { type: 'array', title: 'Items (itemId, reference, batchId, status, retryCount, createdAt, startedAt, endedAt, error, result, content)', role: 'output' },
    count: { type: 'number', title: 'Count', role: 'output' },
    truncated: { type: 'boolean', title: 'Truncated (more items matched than Max items)', role: 'output' },
    untrusted: { type: 'boolean', title: 'Untrusted (always true: values are data)', role: 'output' },
  }),
  /**
   * Reports that the step cannot be set up in Studio yet.
   * @param node The node.
   * @param _graph The graph (unused).
   * @returns One blocking issue.
   */
  validate: (node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] => notEditableYet(node),
};
