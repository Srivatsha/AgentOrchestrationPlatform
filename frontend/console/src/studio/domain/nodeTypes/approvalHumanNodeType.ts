// File: approvalHumanNodeType.ts
// The "approval.human" node type - the real durable HITL wait node
// (AgentPlatform.AgentRunner's HumanApprovalNodeExecutor, matching WorkflowReplayTests'
// "HumanApproval" node exactly: AssigneeRule/SlaWindowMinutes properties). This is the one node
// type this chunk's own AX brief singles out by name: it must render with an accent-tint fill/
// accent stroke and the literal sublabel "HITL wait — pauses the run", matching atlas §02's own
// visual language rather than a Studio-invented one - see NodeShape.tsx for where that rendering
// actually happens; this file only supplies the displayName/subLabel/schema/validate contract.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { validateAgainstSchema } from './schemaValidation';

/** The real, replay-proven node type id. */
export const APPROVAL_HUMAN_TYPE_ID = 'approval.human';

const schema: JsonSchema = {
  AssigneeRule: { type: 'string', title: 'Assignee rule', required: true, default: 'role:Approver', role: 'config', description: 'e.g. "role:Approver" - who the real Approvals service routes this task to.' },
  SlaWindowMinutes: { type: 'number', title: 'SLA window (minutes)', required: true, default: '1440', role: 'config', description: 'The deadline shown to the approver and surfaced on the run timeline - never buried, per this chunk\'s own AX requirement.' },
};

/** What a Human Approval node produces once resolved - authoring-time documentation only, see getOutputSchema's own doc comment on INodeTypeDefinition. */
const outputSchema: JsonSchema = {
  // The runner emits {"decision": "<code>"} only; there is no comment field in the output today.
  decision: { type: 'string', title: 'Decision', role: 'output' },
};

/** The "approval.human" node type definition. */
export const approvalHumanNodeType: INodeTypeDefinition = {
  typeId: APPROVAL_HUMAN_TYPE_ID,
  category: 'human',
  displayName: 'Human Approval',
  paletteGroup: 'Human',
  subLabel: 'HITL wait — pauses the run',
  /** Exposes this type's fixed property schema (AssigneeRule/SlaWindowMinutes) to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /** Exposes the Decision/Comment this node type produces once resolved - see this method's own doc comment on INodeTypeDefinition for why this is authoring-time-only. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a Human Approval node's properties and its two structural rules.
   *
   * Steps:
   * 1. Run the generic schema check (AssigneeRule/SlaWindowMinutes required) via
   *    validateAgainstSchema.
   * 2. Additionally require SlaWindowMinutes, when present, to parse as a positive number - the
   *    schema check alone only confirms the field is set, not that the SLA deadline it drives
   *    (shown to the approver and surfaced on the run timeline, never buried) is a real, usable
   *    duration.
   * 3. Additionally require at least one outgoing edge: an approval node with none would leave a
   *    run with nowhere to resume once approved or rejected - a graph-shape concern no
   *    property-only check can see.
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, APPROVAL_HUMAN_TYPE_ID);

    const slaRaw = node.properties.SlaWindowMinutes;
    if (slaRaw !== undefined && (!Number.isFinite(Number(slaRaw)) || Number(slaRaw) <= 0)) {
      issues.push({
        severity: 'blocking',
        code: 'APPROVAL_INVALID_SLA_WINDOW',
        message: `Human Approval node "${node.nodeId}" SlaWindowMinutes must be a positive number.`,
        nodeId: node.nodeId,
      });
    }

    const outgoing = graph.edges.filter((e) => e.fromNodeId === node.nodeId);
    if (outgoing.length === 0) {
      issues.push({
        severity: 'blocking',
        code: 'APPROVAL_NO_OUTGOING_EDGE',
        message: `Human Approval node "${node.nodeId}" has no outgoing edge - the run would have nowhere to resume once approved/rejected.`,
        nodeId: node.nodeId,
      });
    }

    return issues;
  },
};
