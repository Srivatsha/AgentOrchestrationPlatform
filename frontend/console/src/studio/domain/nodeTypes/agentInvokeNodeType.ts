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
import { RETRY_POLICY_SCHEMA, validateRetryPolicy } from './retryPolicy';

/** Must match the Agent Runner's agent.invoke executor node type. */
export const AGENT_INVOKE_TYPE_ID = 'agent.invoke';

/** The property keys, shared with the editor and tests so the spelling lives in one place. */
export const AGENT_ID_KEY = 'AgentId';
export const AGENT_VERSION_ID_KEY = 'AgentVersionId';

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const schema: JsonSchema = {
  ...RETRY_POLICY_SCHEMA,
  TaskInput: {
    type: 'string',
    title: 'Task input (optional)',
    role: 'input',
    bindable: true,
    description: "What the agent is asked to work on. Empty means the previous node's output. Supports bindings such as {{nodes.fetch.output.body}}.",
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

/** What an agent.invoke produces: the agent's final answer (authoring-time documentation; matches harness.turn's key so downstream bindings read alike). */
const outputSchema: JsonSchema = {
  turnText: { type: 'string', title: "Agent's final answer", role: 'output' },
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
  /** Documents the agent's final answer as this node's output. */
  getOutputSchema: () => outputSchema,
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

    return [...issues, ...validateRetryPolicy(node, AGENT_INVOKE_TYPE_ID)];
  },
};
