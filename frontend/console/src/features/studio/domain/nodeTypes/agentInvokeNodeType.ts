// File: agentInvokeNodeType.ts
// The "agent.invoke" node type: runs a reusable Agent (component-technical-specification.md §21) pinned
// to ONE exact, Published version. Guarantees this definition documents and validates:
//   * The node stores the pin as two ids (AgentId, AgentVersionId), never "latest": a workflow keeps
//     running the version it was authored against even after a newer one is published.
//   * Only a Published version may be pinned. The tools the agent may call, its model alias and its
//     limits all come from that version (its allow-list), never from this node or from model output.
//   * Property keys are PascalCase like harness.turn's (SystemInstructions, TaskInput); the Agent
//     Runner's agent.invoke executor reads AgentId, AgentVersionId and TaskInput.
// Studio checks the reference is present and well formed; whether the pin is Published is checked here
// only when the caller supplies the catalog's answer (NodeValidationContext.agentVersionPins), and the
// server-side promotion gate checks it regardless.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema, NodeValidationContext } from './INodeTypeDefinition';
import { parseSchemaText } from '../dataMapping/schemaPaths';
import { CONTINUE_ON_FAILURE_SCHEMA, RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';

/** Must match the Agent Runner's agent.invoke executor node type. */
export const AGENT_INVOKE_TYPE_ID = 'agent.invoke';

/** The property keys, shared with the editor and tests so the spelling lives in one place. */
export const AGENT_ID_KEY = 'AgentId';
export const AGENT_VERSION_ID_KEY = 'AgentVersionId';
/** The typed-input property: a JSON object of input field names to a binding or a literal (build-agent-contracts). */
export const INPUT_BINDINGS_KEY = 'InputBindings';

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The opt-in property key; matches the Runner's BrowserCrashPolicy.RetryAfterBrowserCrashKey. */
export const RETRY_AFTER_BROWSER_CRASH_KEY = 'RetryAfterBrowserCrash';

/**
 * The "Retry after a browser crash, even after a click" checkbox. Matches the server descriptor exactly: enum "true"/"false", default "false",
 * not required, config, not bindable; stored as the string the Runner reads (BrowserCrashPolicy.ReadOptIn) and rendered as a checkbox.
 */
const RETRY_AFTER_BROWSER_CRASH_SCHEMA: JsonSchema = {
  [RETRY_AFTER_BROWSER_CRASH_KEY]: {
    type: 'enum',
    title: 'Retry after a browser crash, even after a click',
    role: 'config',
    default: 'false',
    enumValues: ['true', 'false'],
    format: 'checkbox',
    description:
      "Retry after a browser crash, even after a click. Only matters when Max attempts is above 1. A browser crash is retried by this step's retry settings, but a step that already clicked or submitted is not retried unless this is ticked; sign-in clicks count as submitting.",
  },
};

const schema: JsonSchema = {
  ...RETRY_POLICY_SCHEMA,
  ...CONTINUE_ON_FAILURE_SCHEMA,
  ...RETRY_AFTER_BROWSER_CRASH_SCHEMA,
  TaskInput: {
    type: 'string',
    title: 'Task input (optional)',
    role: 'input',
    bindable: true,
    description: "What the agent is asked to work on. Empty means the previous node's output. Supports bindings such as {{nodes.fetch.output.body}}.",
  },
  [INPUT_BINDINGS_KEY]: {
    type: 'string',
    title: 'Input fields',
    role: 'input',
    bindable: true,
    multiline: true,
    format: 'json',
    picker: 'agentInput',
    description:
      'For an agent version that declares an input schema: a JSON object of its input fields, each a binding or a literal, for example {"vendor": "{{nodes.extract.output.result.vendorName}}", "currency": "USD"}. A value that is exactly one binding keeps its type. Wrap a value as {"$optional": "{{...}}"} to leave the field out when the path is missing.',
  },
  [AGENT_ID_KEY]: {
    type: 'string',
    title: 'Agent',
    required: true,
    role: 'config',
    picker: 'agent',
    description: 'The reusable agent to run. Pick the agent, then pin one Published version of it.',
  },
  [AGENT_VERSION_ID_KEY]: {
    type: 'string',
    title: 'Agent version',
    required: true,
    role: 'config',
    picker: 'agentVersion',
    description: 'The exact Published version this step runs. There is no "latest": a newer version never changes this step.',
  },
};

/**
 * What an agent.invoke produces: the agent's final answer (turnText, matching harness.turn's key so downstream bindings read alike)
 * plus the result envelope fields (build-agent-contracts): status, result, summary, artifacts, evidence, issues, confidence and,
 * for an agent without an output schema, text. The typed picker refines `result` from the pinned version's output schema.
 */
const outputSchema: JsonSchema = {
  turnText: { type: 'string', title: "Agent's final answer", role: 'output' },
  status: { type: 'string', title: 'status', role: 'output' },
  result: { type: 'object', title: 'result', role: 'output' },
  summary: { type: 'string', title: 'summary', role: 'output' },
  artifacts: { type: 'array', title: 'artifacts', role: 'output' },
  evidence: { type: 'array', title: 'evidence', role: 'output' },
  issues: { type: 'array', title: 'issues', role: 'output' },
  confidence: { type: 'number', title: 'confidence', role: 'output' },
  text: { type: 'string', title: 'text', role: 'output' },
};

/** The "agent.invoke" node type definition. */
export const agentInvokeNodeType: INodeTypeDefinition = {
  typeId: AGENT_INVOKE_TYPE_ID,
  category: 'action',
  displayName: 'Agent',
  paletteGroup: 'Actions',
  glyph: 'agent',
  subLabel: 'Runs a pinned agent version',
  /** Exposes TaskInput, AgentId and AgentVersionId to the property editor. */
  getPropertySchema: () => schema,
  /** Documents the agent's final answer and the result envelope as this node's output. */
  getOutputSchema: () => outputSchema,
  /**
   * Decides whether TaskInput or the typed InputBindings applies to this node.
   *
   * Steps:
   * 1. Every property other than those two always applies.
   * 2. When the pinned version's input schema is known (non-blank and a JSON object), InputBindings applies and TaskInput does not (the agent takes named fields, not free text).
   * 3. Otherwise TaskInput applies, and InputBindings only when it already holds a value (so it is never hidden while it matters).
   */
  isPropertyApplicable(node: GraphNode, key: string, context?: Pick<NodeValidationContext, 'agentContracts'>): boolean {
    if (key !== INPUT_BINDINGS_KEY && key !== 'TaskInput') return true;
    const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
    const inputSchema = versionId === '' ? null : context?.agentContracts?.get(versionId)?.inputSchemaJson ?? null;
    const typed = parseSchemaText(inputSchema).ok && (inputSchema ?? '').trim() !== '';
    if (key === 'TaskInput') return !typed;
    return typed || (node.properties[INPUT_BINDINGS_KEY] ?? '').trim() !== '';
  },
  /**
   * Validates an agent.invoke node.
   *
   * Steps:
   * 1. Both AgentId and AgentVersionId must be present: one AGENT_REFERENCE_MISSING per absent key.
   * 2. A present id must look like a GUID (AGENT_REFERENCE_INVALID), the shape the catalog issues.
   * 3. Check the optional retry policy keys (MaxAttempts, BackoffSeconds, TimeoutSeconds) the Runner applies to every node but decision, terminal and approval.human.
   * 4. When the caller knows the catalog's answer for the pinned version, a Draft pin is
   *    AGENT_VERSION_NOT_PUBLISHED and an unknown one is AGENT_VERSION_NOT_FOUND; an unknown answer is skipped.
   */
  validate(node: GraphNode, _graph: WorkflowGraph, context?: NodeValidationContext): ValidationIssue[] {
    const issues: ValidationIssue[] = [];
    const reference = (key: string, label: string): string => {
      const raw = node.properties[key];
      const value = typeof raw === 'string' ? raw.trim() : '';
      if (value === '') {
        issues.push({ severity: 'blocking', code: 'AGENT_REFERENCE_MISSING', message: `Agent node "${node.nodeId}" has no ${label}. Pick an agent and pin a Published version.`, nodeId: node.nodeId });
      } else if (!GUID_PATTERN.test(value)) {
        issues.push({ severity: 'blocking', code: 'AGENT_REFERENCE_INVALID', message: `Agent node "${node.nodeId}" ${label} "${value}" is not an id (expected a GUID).`, nodeId: node.nodeId });
      }
      return value;
    };

    reference(AGENT_ID_KEY, 'agent');
    const versionId = reference(AGENT_VERSION_ID_KEY, 'pinned agent version');

    const status = versionId === '' ? undefined : context?.agentVersionPins?.get(versionId.toLowerCase());
    if (status === 'draft') {
      issues.push({ severity: 'blocking', code: 'AGENT_VERSION_NOT_PUBLISHED', message: `Agent node "${node.nodeId}" pins a version that is not Published. Publish it, or pin a Published version.`, nodeId: node.nodeId });
    } else if (status === 'not-found') {
      issues.push({ severity: 'blocking', code: 'AGENT_VERSION_NOT_FOUND', message: `Agent node "${node.nodeId}" pins a version that was not found in the agent catalog.`, nodeId: node.nodeId });
    }

    const bindingsText = node.properties[INPUT_BINDINGS_KEY];
    if (bindingsText !== undefined && bindingsText.trim() !== '') {
      let problem: string | null = null;
      try {
        const value: unknown = JSON.parse(bindingsText);
        if (typeof value !== 'object' || value === null || Array.isArray(value)) problem = 'must be a JSON object of input field names';
      } catch {
        problem = 'is not valid JSON';
      }
      if (problem) issues.push({ severity: 'blocking', code: 'AGENT_INPUT_BINDINGS_INVALID', message: `Agent node "${node.nodeId}" input fields ${problem}.`, nodeId: node.nodeId });
    }

    return [...issues, ...validateRetryPolicy(node, AGENT_INVOKE_TYPE_ID)];
  },
};
