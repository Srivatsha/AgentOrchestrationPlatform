// File: transformSetNodeType.ts
// The "transform.set" node type: builds a new JSON object from expressions, so a workflow can pick
// the few values it needs out of a big response, rename them, combine them with workflow input or
// assets, and hand a clean object to the next node. It is the data-flow equivalent of a "set
// variable" step (deferred from the flow-control wave to this one).
//
// RUNTIME (Agent Runner, NodeBindings.TryExecuteTransform, run inline by the orchestrator - no
// activity, so it adds nothing to DTF history):
//   * Fields: one `name = expression` per line. A value that is exactly one binding keeps its JSON
//     type (a number stays a number, an object stays an object); anything else is text, with every
//     binding in it replaced by its value. Blank lines and lines starting with # are ignored.
//   * Mode replace (default): the output is exactly the listed fields. Mode merge: the previous node's
//     output object is kept and the listed fields are set on top of it.
//   * A binding that does not resolve FAILS the node with a message naming the field - never a blank.
// There is no scripting: only the binding syntax of dataMapping/bindingSyntax.ts is available.

import { parseTransformFields } from '../dataMapping/transformFields';
import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { validateAgainstSchema } from './schemaValidation';

/** Must match ControlNodeTypes.Transform / NodeBindings.TransformNodeType in the Agent Runner. */
export const TRANSFORM_SET_TYPE_ID = 'transform.set';

const schema: JsonSchema = {
  Fields: {
    type: 'string',
    title: 'Fields',
    required: true,
    role: 'input',
    bindable: true,
    multiline: true,
    description: 'One "name = value" per line, e.g. amount = {{input.amount}}. A value that is a single binding keeps its type; otherwise it is text.',
  },
  Mode: {
    type: 'enum',
    title: 'Mode',
    default: 'replace',
    role: 'config',
    enumValues: ['replace', 'merge'],
    description: "'replace' outputs only the fields listed; 'merge' keeps the previous node's output object and sets these fields on top.",
  },
};

/** The "transform.set" node type definition. */
export const transformSetNodeType: INodeTypeDefinition = {
  typeId: TRANSFORM_SET_TYPE_ID,
  category: 'action',
  displayName: 'Transform Data',
  paletteGroup: 'Flow control',
  subLabel: 'Set or reshape values',
  /** Exposes Fields/Mode to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /**
   * The output depends on this node's own Fields (and, in merge mode, on whatever the previous node
   * produced, which the picker cannot know - so only the listed fields are offered/checked).
   */
  getOutputSchema(node?: GraphNode): JsonSchema {
    const parsed = node ? parseTransformFields(node.properties['Fields']) : null;
    const out: Record<string, JsonSchema[string]> = {};
    for (const field of parsed?.fields ?? []) {
      out[field.name] = { type: 'string', title: field.name, role: 'output' };
    }
    return out;
  },
  /**
   * Validates a transform: the schema, then that Fields parses (>= 1 well-formed, unique `name = value`
   * line, none starting with a digit). Binding references inside the values are checked by the
   * graph-level binding validation (reachability, unknown nodes/fields), not here.
   */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, TRANSFORM_SET_TYPE_ID);
    const fieldsText = node.properties['Fields'];
    if (fieldsText !== undefined && fieldsText.trim() !== '') {
      const parsed = parseTransformFields(fieldsText);
      if (parsed.error !== null) {
        issues.push({
          severity: 'blocking',
          code: 'TRANSFORM_FIELDS_INVALID',
          message: `Transform "${node.nodeId}": ${parsed.error}`,
          nodeId: node.nodeId,
        });
      } else if (parsed.fields.length === 0) {
        issues.push({
          severity: 'blocking',
          code: 'TRANSFORM_FIELDS_INVALID',
          message: `Transform "${node.nodeId}" needs at least one "name = value" line in Fields.`,
          nodeId: node.nodeId,
        });
      }
    }
    return issues;
  },
};
