// File: routerNodeType.ts
// The "agent.router" node type, labelled "Router" in the palette next to Decision (queue step 17.1a, ADR 0007 section 6). An agent picks exactly one of the lines the
// author draws out of this step and says why; the author names each line and describes it, and must also choose a fallback line (taken, with the reason "fallback" and a
// plain cause, when the agent cannot decide). The definition matches the server descriptor (nodeTypes.server.json, from NodeTypeDescriptorCatalog) exactly, and its
// validate() applies the server's own rules (routerRules.ts mirrors RouterContract and RouterRules) so Studio and the server agree on what can be published.
//   * Lines is workflow version data: JSON text, a list of { edgeId, name, description }, one per outgoing connection. FallbackLine holds a line name.
//   * Unlike other steps a Router has no retry keys; TimeoutSeconds bounds the wait and its expiry takes the fallback.
//   * The agent pin is two literal ids (AgentId, AgentVersionId), a Published version, like an agent step's.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema, NodeValidationContext } from './INodeTypeDefinition';
import { AGENT_ID_KEY, AGENT_VERSION_ID_KEY } from './agentInvokeNodeType';
import { checkRouterConnections, isValidRouterTimeout, ROUTER_FALLBACK_KEY, ROUTER_LINES_KEY, ROUTER_MAX_TIMEOUT_SECONDS, ROUTER_TIMEOUT_KEY, ROUTER_TYPE_ID, routerAgentShapeProblem } from './routerRules';
import { validateAgainstSchema } from './schemaValidation';

export { ROUTER_TYPE_ID };

const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const schema: JsonSchema = {
  [AGENT_ID_KEY]: {
    type: 'string',
    title: 'Agent',
    required: true,
    role: 'config',
    picker: 'agent',
    description: 'The agent that decides. Pick the agent, then pin one Published version of it. Use an agent made for classifying, such as one from the Classifier / Router template.',
  },
  [AGENT_VERSION_ID_KEY]: {
    type: 'string',
    title: 'Agent version',
    required: true,
    role: 'config',
    picker: 'agentVersion',
    description: 'The exact Published version that decides. There is no "latest": a newer version never changes this step.',
  },
  TaskInput: {
    type: 'string',
    title: 'What the agent reads',
    role: 'input',
    bindable: true,
    description: "The item the agent classifies: text or a JSON value. Empty means the previous node's output. Supports bindings such as {{nodes.extract.output.result}}.",
  },
  [ROUTER_LINES_KEY]: {
    type: 'string',
    title: 'Lines',
    required: true,
    role: 'config',
    picker: 'routerLines',
    description: 'One line for each connection leaving this step. Give each a short name and a description of what belongs on it. At least 2 and at most 50 lines.',
  },
  [ROUTER_FALLBACK_KEY]: {
    type: 'string',
    title: 'Fallback line',
    required: true,
    role: 'config',
    picker: 'routerFallback',
    description: "The line taken when the agent cannot decide: the model fails or times out, the answer is still not one of the lines after one repair, or the budget is used up.",
  },
  [ROUTER_TIMEOUT_KEY]: {
    type: 'number',
    title: 'Wait limit in seconds (optional)',
    role: 'config',
    min: 0,
    max: ROUTER_MAX_TIMEOUT_SECONDS,
    description: 'The most seconds to wait for the agent (0 to 86,400; 0 or empty means no limit from this step). When it runs out the fallback line is taken. A Router has no retries: the fallback takes their place.',
  },
};

/** What a Router produces, matching the server descriptor's outputs, so later steps can bind to them. */
const outputSchema: JsonSchema = {
  line: { type: 'string', title: 'line', role: 'output' },
  reason: { type: 'string', title: 'reason', role: 'output' },
  fallback: { type: 'boolean', title: 'fallback', role: 'output' },
  cause: { type: 'string', title: 'cause', role: 'output' },
  fallbackLine: { type: 'string', title: 'fallbackLine', role: 'output' },
  status: { type: 'string', title: 'status', role: 'output' },
  lines: { type: 'array', title: 'lines', role: 'output' },
};

/**
 * Checks the pinned agent version the way the server's RouterRules.CheckPin does, as far as Studio knows.
 * @param node The Router node.
 * @param context What the catalog says about pinned versions (absent entries mean not known yet, so the check is skipped).
 * @returns The problems with the pin.
 * @remarks
 * Steps:
 * 1. A blank version id is the required-property rule's to report; a value that is not an id is AGENT_PIN_INVALID.
 * 2. A version the catalog says is not found is AGENT_PIN_NOT_FOUND; a Draft one is AGENT_VERSION_NOT_PUBLISHED.
 * 3. When the version's schemas are known, they must fit the Classifier / Router shape (ROUTER_AGENT_UNFIT). Whether the agent pins tools, and whether it is archived, are for the server to say.
 */
function pinIssues(node: GraphNode, context: NodeValidationContext | undefined): ValidationIssue[] {
  const issues: ValidationIssue[] = [];
  const name = `'${node.displayName && node.displayName.trim() !== '' ? node.displayName : node.nodeId}'`;
  const push = (code: string, message: string) => issues.push({ severity: 'blocking', code, message, nodeId: node.nodeId });
  const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim();
  const agentId = (node.properties[AGENT_ID_KEY] ?? '').trim();
  if (versionId === '') return issues;
  if (!GUID_PATTERN.test(versionId) || (agentId !== '' && !GUID_PATTERN.test(agentId))) {
    push('AGENT_PIN_INVALID', `${name} must pin an exact agent version (an id), not a binding or 'latest'.`);
    return issues;
  }
  const key = versionId.toLowerCase();
  const status = context?.agentVersionPins?.get(key);
  if (status === 'not-found') {
    push('AGENT_PIN_NOT_FOUND', `${name} pins an agent version that does not exist.`);
    return issues;
  }
  if (status === 'draft') push('AGENT_VERSION_NOT_PUBLISHED', `${name} pins an agent version that is not published yet.`);
  const contract = context?.agentContracts?.get(key);
  if (contract) {
    const shape = routerAgentShapeProblem(contract.inputSchemaJson, contract.outputSchemaJson);
    if (shape) push('ROUTER_AGENT_UNFIT', `${name}: ${shape}`);
  }
  return issues;
}

/** The "agent.router" node type definition. */
export const routerNodeType: INodeTypeDefinition = {
  typeId: ROUTER_TYPE_ID,
  category: 'decision',
  displayName: 'Router',
  paletteGroup: 'Logic',
  glyph: 'agent',
  subLabel: 'An agent picks one line',
  /** Exposes the pin, what the agent reads, the lines, the fallback and the wait limit to the property editor. */
  getPropertySchema: () => schema,
  /** Documents the line taken, the reason, the fallback facts and the lines as this node's output. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a Router node with the server's own rules.
   *
   * Steps:
   * 1. Required properties (agent, version, lines, fallback) through the generic schema check.
   * 2. The lines and fallback, and the lines against this node's outgoing connections (checkRouterConnections): 2 to 50 lines, valid unique names, descriptions, a fallback that names a drawn line, every normal connection carrying a line, no line on a failure connection. A missing fallback is reported once, as ROUTER_FALLBACK_MISSING.
   * 3. TimeoutSeconds, when set, must be a whole number from 0 to 86,400 (ROUTER_TIMEOUT_INVALID).
   * 4. The pinned agent version (pinIssues).
   */
  validate(node: GraphNode, graph: WorkflowGraph, context?: NodeValidationContext): ValidationIssue[] {
    // The lines and the fallback are judged by the shared rule below, which has its own words for "missing", so the generic required check skips them.
    const required = validateAgainstSchema(node, schema, ROUTER_TYPE_ID).filter((i) => !i.message.includes(`"${schema[ROUTER_LINES_KEY]!.title}"`) && !i.message.includes(`"${schema[ROUTER_FALLBACK_KEY]!.title}"`));
    const issues: ValidationIssue[] = [...required];
    const outgoing = graph.edges.filter((e) => e.fromNodeId === node.nodeId);
    const name = `'${node.displayName && node.displayName.trim() !== '' ? node.displayName : node.nodeId}'`;
    for (const problem of checkRouterConnections(node.properties, outgoing)) {
      issues.push({ severity: 'blocking', code: problem.code, message: `${name}: ${problem.message}`, nodeId: node.nodeId });
    }
    if (!isValidRouterTimeout(node.properties[ROUTER_TIMEOUT_KEY])) {
      issues.push({ severity: 'blocking', code: 'ROUTER_TIMEOUT_INVALID', message: `${name}: TimeoutSeconds must be a whole number from 0 to ${ROUTER_MAX_TIMEOUT_SECONDS}.`, nodeId: node.nodeId });
    }
    return [...issues, ...pinIssues(node, context)];
  },
};
