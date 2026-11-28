// File: toolRunNodeType.ts
// The "tool.run" node type: runs ONE pinned, Published version of a tool from the Agent Hub directly, with no model
// (build-run-tool-step). It goes through the same governed path an agent's tool call uses on the server: the tool's
// connection and fixed parameters apply, a fixed parameter cannot be overridden by Arguments, at most 1,000 records
// come back (truncated says when there were more) and a large result is stored as an artifact. Guarantees documented here:
//   * The pin is two literal ids (ToolId, ToolVersionId), never a binding and never "latest": a newer tool version never
//     changes this step. Both are config properties and not bindable.
//   * Arguments is the only bindable property: one `name = value` per line (the transform.set Fields syntax, at most 50 lines);
//     a value that is a single binding keeps its type. MaxRecords (1 to 1,000) can only lower the tool's own cap.
//   * Property keys are PascalCase and must match the Agent Runner's tool.run executor and the descriptor in
//     nodeTypes.server.json (the parity test compares them).
// Studio checks shape (ids present and GUIDs, MaxRecords range, Arguments parses and uses declared names where the tool is known);
// whether the version is Published, archived or reachable is checked by the server's save and promotion gate with the codes
// TOOL_VERSION_NOT_PUBLISHED, TOOL_ARCHIVED, TOOL_VERSION_NOT_FOUND, OPERATION_NOT_AVAILABLE and CONNECTION_CHANGED.

import { MAX_TOOL_ARGUMENTS } from '../dataMapping/toolArguments';
import { parseTransformFields } from '../dataMapping/transformFields';
import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { CONTINUE_ON_FAILURE_SCHEMA, RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';
import { validateAgainstSchema } from './schemaValidation';

/** Must match the Agent Runner's tool.run executor node type. */
export const TOOL_RUN_TYPE_ID = 'tool.run';

/** The property keys, shared with the editor and tests so the spelling lives in one place. */
export const TOOL_ID_KEY = 'ToolId';
export const TOOL_VERSION_ID_KEY = 'ToolVersionId';
export const TOOL_ARGUMENTS_KEY = 'Arguments';
export const TOOL_MAX_RECORDS_KEY = 'MaxRecords';

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const schema: JsonSchema = {
  ...RETRY_POLICY_SCHEMA,
  ...CONTINUE_ON_FAILURE_SCHEMA,
  [TOOL_ARGUMENTS_KEY]: {
    type: 'string',
    title: 'Arguments (optional)',
    role: 'input',
    bindable: true,
    multiline: true,
    picker: 'toolArguments',
    description: "The values for the tool's input fields, one \"name = value\" per line. A value that is a single binding keeps its type. A parameter the tool fixes cannot be set here.",
  },
  [TOOL_ID_KEY]: {
    type: 'string',
    title: 'Tool',
    required: true,
    role: 'config',
    picker: 'tool',
    description: 'The tool to run. Pick the tool, then pin one Published version of it.',
  },
  [TOOL_VERSION_ID_KEY]: {
    type: 'string',
    title: 'Tool version',
    required: true,
    role: 'config',
    picker: 'toolVersion',
    description: 'The exact Published version this step runs. There is no "latest": a newer version never changes this step.',
  },
  [TOOL_MAX_RECORDS_KEY]: {
    type: 'number',
    title: 'Max records (optional)',
    role: 'config',
    description: 'Return at most this many records (1 to 1,000). It can only lower the tool and connection cap, never raise it.',
  },
};

/** What a tool.run produces: the result envelope (the exact names the Agent Runner emits). */
const outputSchema: JsonSchema = {
  summary: { type: 'string', title: 'Summary (rowCount, columns)', role: 'output' },
  sample: { type: 'string', title: 'Sample records', role: 'output' },
  artifactRef: { type: 'string', title: 'Artifact reference (full result)', role: 'output' },
  truncated: { type: 'string', title: 'Truncated (more records than the cap)', role: 'output' },
  rowCount: { type: 'number', title: 'Row count', role: 'output' },
};

/** The "tool.run" node type definition. */
export const toolRunNodeType: INodeTypeDefinition = {
  typeId: TOOL_RUN_TYPE_ID,
  category: 'action',
  displayName: 'Run tool',
  paletteGroup: 'Actions',
  glyph: 'tool',
  subLabel: 'Runs a pinned tool version, no model',
  /** Exposes the pin, Arguments, MaxRecords and the retry keys to the property editor. */
  getPropertySchema: () => schema,
  /** Documents the result envelope as this node's output. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a tool.run node.
   *
   * Steps:
   * 1. Required properties (ToolId, ToolVersionId) must be present: MISSING_REQUIRED_PROPERTY, like the server's promotion check.
   * 2. A present id must be a literal GUID, so a binding or the word latest is TOOL_PIN_INVALID.
   * 3. MaxRecords, when set, must be a whole number from 1 to 1,000: MAX_RECORDS_INVALID.
   * 4. Arguments must parse as `name = value` lines (at most 50): TOOL_ARGUMENTS_INVALID. Whether each name is an input of the pinned
   *    tool is shown by the property editor (it has the tool loaded) and checked by the server when the step runs.
   * 5. Add the optional retry policy check.
   */
  validate(node: GraphNode, _graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, TOOL_RUN_TYPE_ID);
    const blocking = (code: string, message: string) => issues.push({ severity: 'blocking', code, message, nodeId: node.nodeId });

    for (const [key, label] of [[TOOL_ID_KEY, 'tool'], [TOOL_VERSION_ID_KEY, 'pinned tool version']] as const) {
      const value = (node.properties[key] ?? '').trim();
      if (value !== '' && !GUID_PATTERN.test(value)) {
        blocking('TOOL_PIN_INVALID', `Run tool node "${node.nodeId}" ${label} "${value}" must be an exact id (a GUID), not a binding or "latest".`);
      }
    }

    const max = (node.properties[TOOL_MAX_RECORDS_KEY] ?? '').trim();
    if (max !== '' && (!/^\d+$/.test(max) || Number(max) < 1 || Number(max) > 1000)) {
      blocking('MAX_RECORDS_INVALID', `Run tool node "${node.nodeId}" sets Max records to something other than a whole number from 1 to 1,000.`);
    }

    const argumentsText = node.properties[TOOL_ARGUMENTS_KEY];
    if (argumentsText !== undefined && argumentsText.trim() !== '') {
      const parsed = parseTransformFields(argumentsText);
      if (parsed.error !== null) {
        blocking('TOOL_ARGUMENTS_INVALID', `Run tool node "${node.nodeId}": ${parsed.error}`);
      } else if (parsed.fields.length > MAX_TOOL_ARGUMENTS) {
        blocking('TOOL_ARGUMENTS_INVALID', `Run tool node "${node.nodeId}" may define at most ${MAX_TOOL_ARGUMENTS} arguments.`);
      }
    }

    return [...issues, ...validateRetryPolicy(node, TOOL_RUN_TYPE_ID)];
  },
};
