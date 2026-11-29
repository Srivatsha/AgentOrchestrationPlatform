// File: terminalNodeType.ts
// The "terminal" node type - a run's end state (matching WorkflowReplayTests' "Completed"/
// "Rejected" nodes, with an optional Outcome="Failed" property). Atlas §02 draws both terminals
// with a heavier stroke than any other node shape - NodeShape.tsx's terminal branch (isTerminalDefinition)
// is what reproduces that. The server's 'control' category also covers fork, join, for-each and call-workflow,
// so 'is this a terminal' is decided by the type id, never by the category.
// Updated 2026-11-28 (build-queue-dispatch): the End step of a work queue performer also holds Result ("Result for the work queue item", only when the workflow has a
// Queue trigger), Reporting fields, and, for a Failed end, a Reason code and an Error message (a Business failure).

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema, NodeValidationContext } from './INodeTypeDefinition';
import { fieldsMappingProblems, readReportingFields, reportingFieldProblems } from './queueFields';

/** The real, replay-proven node type id. */
export const TERMINAL_TYPE_ID = 'terminal';

const schema: JsonSchema = {
  // Tagged 'config' - an authored, fixed choice (not per-run data and not something this node
  // produces as output - a terminal ends the run, it doesn't hand anything to a downstream node).
  Outcome: { type: 'enum', title: 'Outcome', default: 'Succeeded', role: 'config', enumValues: ['Succeeded', 'Failed'] },
  Result: {
    type: 'string',
    title: 'Result for the work queue item',
    role: 'input',
    bindable: true,
    picker: 'fieldsMapping',
    description: 'Shown only when this workflow has a Queue trigger. Saved on the work queue item, up to 16 KB. Secrets and long tokens are masked.',
  },
  ReportingFields: {
    type: 'string',
    title: 'Reporting fields (optional)',
    role: 'input',
    bindable: true,
    picker: 'reportingFields',
    description: 'Typed fields saved with the work queue item. They are merged over the ones set when the item was added.',
  },
  ReasonCode: {
    type: 'string',
    title: 'Reason code',
    role: 'config',
    description: 'Capital letters, digits and underscores, up to 50, for example TOTAL_MISMATCH. A Failed end with a reason code is a Business failure and the item is not retried.',
  },
  ErrorMessage: {
    type: 'string',
    title: 'Error message',
    role: 'input',
    bindable: true,
    description: 'Up to 500 characters; may use bindings. Secrets are masked.',
  },
};

/** Reason codes: capital letters, digits and underscores, 1 to 50 characters. */
export const REASON_CODE_PATTERN = /^[A-Z0-9_]{1,50}$/;

/** The longest error message the platform keeps. */
export const MAX_ERROR_MESSAGE_LENGTH = 500;

/**
 * True when a definition is the terminal (run end state) type: the canvas draws it as a circle and the validator and
 * simulator treat it as the run's end. The 'control' category is shared with fork, join, for-each and call-workflow
 * (it mirrors the server descriptors), so the type id is the test.
 * @param definition The node type definition, or undefined for an unknown type.
 * @returns True for the terminal type only.
 */
export function isTerminalDefinition(definition: Pick<INodeTypeDefinition, 'typeId'> | undefined): boolean {
  return definition?.typeId === TERMINAL_TYPE_ID;
}

/** The "terminal" node type definition. */
export const terminalNodeType: INodeTypeDefinition = {
  typeId: TERMINAL_TYPE_ID,
  category: 'control',
  displayName: 'Terminal',
  paletteGroup: 'Flow control',
  /** Exposes this type's fixed property schema (the optional Outcome enum) to the property editor. */
  getPropertySchema: () => schema,
  /**
   * Whether a property applies to this End step as configured: Result only for a workflow with a Queue trigger (or when a Result is already saved, which is never hidden),
   * and Reason code and Error message only when the Outcome is Failed. A stored value is never removed.
   * @param node The node.
   * @param key The property key.
   * @param context Carries whether the workflow has a Queue trigger.
   * @returns True when the property is shown.
   */
  isPropertyApplicable(node: GraphNode, key: string, context?: Pick<NodeValidationContext, 'agentContracts' | 'hasQueueTrigger'>): boolean {
    if (key === 'Result') return context?.hasQueueTrigger === true || (node.properties.Result ?? '').trim() !== '';
    if (key === 'ReasonCode' || key === 'ErrorMessage') return node.properties.Outcome === 'Failed';
    return true;
  },
  /**
   * Validates a terminal node's structural rule and its work queue properties.
   *
   * Steps:
   * 1. Skip the generic schema check entirely - Outcome is optional with a default, so there is no
   *    property-level requirement a terminal node can fail.
   * 2. Require zero outgoing edges - UNLESS this specific node is also the graph's own startNodeId.
   *    Added 2026-11-01, fixing a real reported bug: WorkflowStudioPage's own EMPTY_GRAPH seeds every
   *    brand-new workflow with a single node that is BOTH startNodeId AND nodeType 'terminal' (the
   *    "Start / End" placeholder) - so the very first real edge anyone ever added from it, exactly
   *    the first thing a workflow needs to do anything, was unconditionally flagged as this node's
   *    own defect, permanently blocking Publish and halting GraphSimulator one step in (see
   *    GraphSimulator.ts's matching exemption) for literally every workflow ever built from the
   *    default starting graph. A terminal node reached via an INCOMING edge from elsewhere in the
   *    graph is still correctly rejected for having an outgoing edge - only the one playing double
   *    duty as the entry point is exempt, and only for ITS outgoing edge(s).
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues: ValidationIssue[] = [];
    const blocking = (code: string, message: string) => issues.push({ severity: 'blocking', code, message, nodeId: node.nodeId });

    for (const problem of fieldsMappingProblems(node.properties.Result ?? '', false)) blocking('TERMINAL_RESULT_INVALID', `End step "${node.nodeId}": ${problem}`);
    const reporting = readReportingFields(node.properties.ReportingFields ?? '');
    if (!reporting.ok) blocking('TERMINAL_REPORTING_FIELDS_INVALID', `End step "${node.nodeId}": ${reporting.error}`);
    else for (const problem of reportingFieldProblems(reporting.rows)) blocking('TERMINAL_REPORTING_FIELDS_INVALID', `End step "${node.nodeId}": ${problem}`);
    if (node.properties.Outcome === 'Failed') {
      const code = (node.properties.ReasonCode ?? '').trim();
      if (code !== '' && !REASON_CODE_PATTERN.test(code)) blocking('TERMINAL_REASON_CODE_INVALID', `End step "${node.nodeId}": the reason code may contain capital letters, digits and underscores, up to 50.`);
      if ((node.properties.ErrorMessage ?? '').length > MAX_ERROR_MESSAGE_LENGTH) blocking('TERMINAL_ERROR_MESSAGE_TOO_LONG', `End step "${node.nodeId}": the error message may have at most ${MAX_ERROR_MESSAGE_LENGTH} characters.`);
    }

    if (node.nodeId === graph.startNodeId) {
      return issues;
    }

    const outgoing = graph.edges.filter((e) => e.fromNodeId === node.nodeId);
    if (outgoing.length > 0) {
      issues.push({
        severity: 'blocking',
        code: 'TERMINAL_HAS_OUTGOING_EDGE',
        message: `Terminal node "${node.nodeId}" has an outgoing edge - a run cannot continue past a terminal.`,
        nodeId: node.nodeId,
      });
    }

    return issues;
  },
};
