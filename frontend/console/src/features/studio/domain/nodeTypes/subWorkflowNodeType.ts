// File: subWorkflowNodeType.ts
// The "workflow.call" node type: starts another workflow's PROMOTED version as a Durable Task
// Framework sub-orchestration and waits for its result (WorkflowOrchestration.ControlFlow.cs,
// ExecuteSubWorkflowAsync). Runtime guarantees this definition documents:
//   * The target is resolved to its promoted version at execution time (recorded in history, so a
//     promotion mid-run never changes an in-flight run), scoped to the caller's tenant.
//   * The child receives the preceding node's output as its input.
//   * Child failure = this node fails (route it with an OnFailure edge); its output is the child's output.
//   * Guards, all enforced by the runner: the target must be in the caller's project, a workflow cannot
//     call itself, and a run has a limit on calls. Until sub-workflows have their own run identity, the
//     target may only hold decision, terminal, transform, wait, fork/join and for-each nodes, so calls
//     don't nest and it can make no HTTP or LLM call. Studio can't see the target's nodes from here, so
//     a target breaking this passes validation and is refused when the run reaches it.
//
// Authoring-time the target is a workflow id (GUID). A picker UI is a follow-up; until then the id
// is pasted in. "Not itself" can only be checked when the caller passes the current workflow id via
// NodeValidationContext; the runner enforces it regardless.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema, NodeValidationContext } from './INodeTypeDefinition';
import { validateAgainstSchema } from './schemaValidation';
import { CONTINUE_ON_FAILURE_SCHEMA } from './retryPolicy';

/** Must match ControlNodeTypes.SubWorkflow in the Agent Runner. */
export const SUB_WORKFLOW_TYPE_ID = 'workflow.call';

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const schema: JsonSchema = {
  TargetWorkflowId: {
    type: 'string',
    title: 'Target workflow id',
    required: true,
    role: 'config',
    description: "The workflow to call (its id, a GUID). Its currently promoted version runs. Must be a different workflow from this one.",
  },
  ...CONTINUE_ON_FAILURE_SCHEMA,
};

/** What a workflow.call produces: whatever the called workflow's final node output (authoring-time documentation only). */
const outputSchema: JsonSchema = {
  result: { type: 'string', title: "Called workflow's final output", role: 'output' },
};

/** The "workflow.call" node type definition. */
export const subWorkflowNodeType: INodeTypeDefinition = {
  typeId: SUB_WORKFLOW_TYPE_ID,
  category: 'control',
  paletteGroup: 'Flow control',
  glyph: 'subworkflow',
  displayName: 'Call Workflow',
  subLabel: 'Runs another workflow',
  /** Exposes TargetWorkflowId to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /** Documents the called workflow's output as this node's output. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a sub-workflow node.
   *
   * Steps:
   * 1. Generic schema check (a target is required).
   * 2. The target must look like a workflow id (GUID).
   * 3. The target must not be the workflow being edited, when the caller supplied its id.
   */
  validate(node: GraphNode, _graph: WorkflowGraph, context?: NodeValidationContext): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, SUB_WORKFLOW_TYPE_ID);

    const target = node.properties['TargetWorkflowId']?.trim() ?? '';
    if (target !== '') {
      if (!GUID_PATTERN.test(target)) {
        issues.push({
          severity: 'blocking',
          code: 'SUBWORKFLOW_TARGET_NOT_A_WORKFLOW_ID',
          message: `Call-workflow node "${node.nodeId}" target "${target}" is not a workflow id (expected a GUID).`,
          nodeId: node.nodeId,
        });
      } else if (context?.currentWorkflowId && context.currentWorkflowId.toLowerCase() === target.toLowerCase()) {
        issues.push({
          severity: 'blocking',
          code: 'SUBWORKFLOW_SELF_CALL',
          message: `Call-workflow node "${node.nodeId}" targets the workflow it belongs to; a workflow cannot call itself.`,
          nodeId: node.nodeId,
        });
      }
    }

    return issues;
  },
};
