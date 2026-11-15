// File: decisionNodeType.ts
// The "decision" node type - a branch point evaluated by the real Agent Runner's own
// DecisionNodeExecutor (Field/Operator/ExpectedValue, matching WorkflowReplayTests' seeds for
// "DataValidDecision"/"ApprovedDecision" exactly). A decision node is also the natural place to
// author an explicit iteration cap for a loop it guards (Architect decision (2) of this chunk's
// dispatch brief: the cap lives in a cycle-member NODE's properties, since GraphEdge has no
// property bag) - exposed here as the optional MaxIterations field, read generically by
// validation/cycleExitRule.ts regardless of which cycle member declares it.

import { MAX_ITERATIONS_PROPERTY_KEY, type GraphNode, type ValidationIssue, type WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { validateAgainstSchema } from './schemaValidation';

/** The real, replay-proven node type id. */
export const DECISION_TYPE_ID = 'decision';

const schema: JsonSchema = {
  Field: {
    type: 'string',
    title: 'Field',
    required: true,
    role: 'input',
    bindable: true,
    description: "The field of the previous node's output to test, e.g. score - or pick a value from any earlier node with a binding such as {{nodes.score.output.n}} (it must be the only thing in the field).",
  },
  Operator: {
    type: 'enum',
    title: 'Operator',
    required: true,
    default: 'Equals',
    role: 'config',
    enumValues: ['Equals', 'NotEquals', 'GreaterThan', 'GreaterThanOrEqual', 'LessThan', 'LessThanOrEqual'],
  },
  ExpectedValue: { type: 'string', title: 'Expected value', required: true, role: 'config' },
  [MAX_ITERATIONS_PROPERTY_KEY]: {
    type: 'number',
    title: 'Max iterations (optional)',
    role: 'config',
    description: 'If this decision guards a loop, an explicit cap on how many times the loop may re-enter before validation requires a non-Always escape edge instead.',
  },
};

/** The "decision" node type definition. */
export const decisionNodeType: INodeTypeDefinition = {
  typeId: DECISION_TYPE_ID,
  category: 'decision',
  displayName: 'Decision',
  paletteGroup: 'Logic',
  /** Exposes this type's fixed property schema (Field/Operator/ExpectedValue, plus the optional MaxIterations loop-guard field) to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /**
   * Validates a decision node's properties and its one structural rule.
   *
   * Steps:
   * 1. Run the generic schema check (Field/Operator/ExpectedValue required, enum-constrained
   *    Operator) via validateAgainstSchema.
   * 2. Additionally require at least one outgoing edge: a decision node with none is a dead end -
   *    a run could reach it and then have nowhere to go, which no property-schema check alone can
   *    catch since it depends on the graph's edges, not this node's own properties.
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, DECISION_TYPE_ID);

    const outgoing = graph.edges.filter((e) => e.fromNodeId === node.nodeId);
    if (outgoing.length === 0) {
      issues.push({
        severity: 'blocking',
        code: 'DECISION_NO_OUTGOING_EDGE',
        message: `Decision node "${node.nodeId}" has no outgoing edge - it is a dead end.`,
        nodeId: node.nodeId,
      });
    }

    return issues;
  },
};
