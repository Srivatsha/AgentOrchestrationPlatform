// File: dataTransformNodeType.ts
// The "data.transform" node type, shown as "Map Data" (build-agent-contracts, ADR 0002): a deterministic JSON mapping with
// no model and no code. It turns one step's output into the next step's input (typically one agent's result into the
// next agent's typed InputBindings) when the field names differ. Unlike transform.set ("Transform Data") the object can be
// nested and hold lists, and it may declare the JSON Schema of its output so later steps check their bindings against it.
//
// RUNTIME (Agent Runner, an activity): a string that is exactly one binding keeps its JSON type; any other string is text;
// a missing path fails the node (Validation) unless the leaf is {"$optional": "{{...}}"}, which omits the field. Limits:
// 64 KB, 300 values, 8 levels (dataMapping/transformMapping.ts mirrors them). The node is never retried (pure computation),
// so it has no retry keys. The property list below must equal the server descriptor (nodeTypeParity.test.ts).

import { mappingOutputKeys, parseMapping } from '../dataMapping/transformMapping';
import { parseSchemaText } from '../dataMapping/schemaPaths';
import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { validateAgainstSchema } from './schemaValidation';

/** Must match the server descriptor and the Agent Runner's executor node type. */
export const DATA_TRANSFORM_TYPE_ID = 'data.transform';
/** The mapping property key. */
export const MAPPING_KEY = 'Mapping';
/** The optional output schema property key. */
export const TRANSFORM_OUTPUT_SCHEMA_KEY = 'OutputSchemaJson';

const schema: JsonSchema = {
  [MAPPING_KEY]: {
    type: 'string',
    title: 'Mapping',
    required: true,
    role: 'input',
    bindable: true,
    multiline: true,
    format: 'json',
    description:
      'A JSON object whose values are bindings or literals, for example {"subject": {"total": "{{nodes.extract.output.result.total}}"}}. A value that is exactly one binding keeps its type. A missing path fails the step unless you write {"$optional": "{{...}}"}, which leaves the field out instead.',
  },
  [TRANSFORM_OUTPUT_SCHEMA_KEY]: {
    type: 'string',
    title: 'Output schema (optional)',
    role: 'config',
    multiline: true,
    format: 'jsonSchema',
    description: 'A JSON Schema (an object schema) the mapped object must satisfy. When set, later steps that bind to this step are checked against it before a run.',
  },
};

/** The "data.transform" node type definition. */
export const dataTransformNodeType: INodeTypeDefinition = {
  typeId: DATA_TRANSFORM_TYPE_ID,
  category: 'action',
  displayName: 'Map Data',
  paletteGroup: 'Flow control',
  glyph: 'map',
  subLabel: 'Reshape outputs into a typed object',
  /** Exposes Mapping and OutputSchemaJson to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /**
   * The output is exactly the mapped object, so its fields are the Mapping's top-level keys.
   * (The typed picker reads OutputSchemaJson when the node declares one; this list is the fallback.)
   */
  getOutputSchema(node?: GraphNode): JsonSchema {
    const out: Record<string, JsonSchema[string]> = {};
    for (const { key, type } of mappingOutputKeys(node?.properties[MAPPING_KEY])) out[key] = { type, title: key, role: 'output' };
    return out;
  },
  /**
   * Validates a Map Data node.
   *
   * Steps:
   * 1. Generic schema check (Mapping is required).
   * 2. A present Mapping must be a JSON object within the size, value and depth limits (TRANSFORM_MAPPING_INVALID).
   * 3. A present OutputSchemaJson must be a JSON object (TRANSFORM_OUTPUT_SCHEMA_INVALID); the server checks it as a full JSON Schema at save.
   */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, DATA_TRANSFORM_TYPE_ID);
    const mapping = node.properties[MAPPING_KEY];
    if (mapping !== undefined && mapping.trim() !== '') {
      const parsed = parseMapping(mapping);
      if (!parsed.ok) issues.push({ severity: 'blocking', code: 'TRANSFORM_MAPPING_INVALID', message: `Map Data "${node.nodeId}": ${parsed.error}`, nodeId: node.nodeId });
    }
    const outputSchema = node.properties[TRANSFORM_OUTPUT_SCHEMA_KEY];
    if (outputSchema !== undefined && outputSchema.trim() !== '') {
      const parsed = parseSchemaText(outputSchema);
      if (!parsed.ok) issues.push({ severity: 'blocking', code: 'TRANSFORM_OUTPUT_SCHEMA_INVALID', message: `Map Data "${node.nodeId}" output schema: ${parsed.error}`, nodeId: node.nodeId });
    }
    return issues;
  },
};
