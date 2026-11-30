// File: calculateNodeType.ts
// The "transform.calculate" node type (display name "Calculate"): named values calculated from earlier steps' outputs by the Calculate expression language, with no model and
// no code (grammar and limits in src/Expressions/GRAMMAR.md; the C# engine runs it in the Agent Runner's CalculateNodeExecutor). It has one property, Values: one
// `name = expression` per line, a later line can use an earlier name. The output is an object of the named values in line order, bindable as {{nodes.<id>.output.<name>}}.
// The schema below must match the server descriptor exactly (nodeTypeParity.test.ts). Validation parses every line with the TypeScript port of the engine
// (features/studio/domain/calculate) and reports each bad line with its number, like the promotion check does.

import { parseExpressions } from '../calculate/engine';
import type { ExprType } from '../calculate/values';
import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema, JsonSchemaProperty } from './INodeTypeDefinition';
import { validateAgainstSchema } from './schemaValidation';

/** Must match CalculateRules.CalculateNodeType / the descriptor key in the Agent Runner. */
export const CALCULATE_TYPE_ID = 'transform.calculate';

/** The one property: the lines to calculate. */
export const CALCULATE_VALUES_KEY = 'Values';

const schema: JsonSchema = {
  [CALCULATE_VALUES_KEY]: {
    type: 'string',
    title: 'Values to calculate',
    required: true,
    role: 'input',
    bindable: true,
    multiline: true,
    picker: 'calculate',
    description: 'One line per value, written name = expression; a later line can use an earlier name. Bindings such as {{nodes.po.output.unitPrice}} are values.',
  },
};

/**
 * Maps the engine's inferred type to the schema type the binding picker shows.
 * @param type The inferred type of a line.
 * @returns A schema type: number and boolean as such, everything else (text, date, unknown) as string.
 */
function schemaTypeOf(type: ExprType | null): JsonSchemaProperty['type'] {
  return type === 'number' ? 'number' : type === 'bool' ? 'boolean' : 'string';
}

/** The "transform.calculate" node type definition. */
export const calculateNodeType: INodeTypeDefinition = {
  typeId: CALCULATE_TYPE_ID,
  category: 'action',
  displayName: 'Calculate',
  paletteGroup: 'Flow control',
  subLabel: 'Calculate named values',
  /** Exposes Values to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /**
   * The output is the named values of this node's own lines, in line order; later steps pick them with Insert binding.
   * @remarks Steps: parse the lines with the engine's static check; every line that has a readable name is offered (a line with an error still has its name), typed number or boolean when known, else text.
   */
  getOutputSchema(node?: GraphNode): JsonSchema {
    const out: Record<string, JsonSchemaProperty> = {};
    if (!node) return out;
    for (const d of parseExpressions(node.properties[CALCULATE_VALUES_KEY]).diagnostics) {
      if (d.name !== null) out[d.name] = { type: schemaTypeOf(d.outputType), title: d.name, role: 'output' };
    }
    return out;
  },
  outputNote: 'One value per line, named as written. Use {{nodes.<step>.output.<name>}} in later steps, or compare two of them in a Decision.',
  /**
   * Validates a Calculate node: the schema (Values required), then every line with the engine.
   * @remarks Steps: run the generic schema check; for each line the engine refuses (syntax, unknown name or function, wrong arguments, duplicate name, limits) add one blocking CALCULATE_EXPRESSION_INVALID issue carrying the engine's message with its line number. Runtime errors such as dividing by zero are not static errors and are not reported here.
   */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, CALCULATE_TYPE_ID);
    const text = node.properties[CALCULATE_VALUES_KEY];
    if (typeof text === 'string' && text.trim() !== '') {
      const label = node.displayName?.trim() ? node.displayName.trim() : node.nodeId;
      for (const d of parseExpressions(text).diagnostics) {
        if (d.error) {
          issues.push({ severity: 'blocking', code: 'CALCULATE_EXPRESSION_INVALID', message: `'${label}' has an expression that cannot run. ${d.error.message}`, nodeId: node.nodeId });
        }
      }
    }
    return issues;
  },
};
