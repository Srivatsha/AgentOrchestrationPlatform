// File: aiWorkflowEditParser.ts
// Added 2026-11-01, per the user's own request: "based on the chat box, ai should be able to
// build/edit/update the workflow nodes." Parses a structured "workflow-operations" JSON block out
// of the AI assistant's reply text and translates it into real GraphAction values - the SAME
// action vocabulary the manual canvas/toolbar/property-editor UI already dispatches through, so an
// AI-proposed change is not a second, parallel mutation path: it goes through the identical
// undo/redo history and the identical eventual server-side GraphValidator on Publish as any
// hand-made edit. Pure logic, no React/network - independently testable, and deliberately
// over-cautious: EVERY operation in a batch is validated before ANY of them is applied (see
// parseAiWorkflowEditBlock's own remarks), so a partially-malformed response from the model can
// never leave the graph in a half-edited, confusing state.

import type { EdgeConditionType, GraphEdge, GraphNode, WorkflowGraph } from '../types';
import type { NodeTypeRegistry } from '../nodeTypes/registry';
import { applyGraphEdit, type GraphAction } from '../../state/graphHistoryReducer';

/** The fenced-code-block language tag the system prompt instructs the model to use - see WorkflowStudioChatController.cs's own SystemPromptPrefix. */
const OPERATIONS_BLOCK_LANGUAGE_TAG = 'workflow-operations';

/** One operation the model may propose, one-to-one with a GraphAction variant (minus LOAD_GRAPH/UNDO/REDO/APPLY_BATCH, which the model never proposes directly). */
export type AiGraphOperation =
  | { op: 'add_node'; nodeId: string; nodeType: string; displayName?: string; properties?: Record<string, string> }
  | { op: 'add_edge'; edgeId?: string; fromNodeId: string; toNodeId: string; conditionType?: string }
  | { op: 'update_node'; nodeId: string; displayName?: string; properties?: Record<string, string> }
  | { op: 'remove_node'; nodeId: string }
  | { op: 'remove_edge'; edgeId: string }
  | { op: 'set_start_node'; nodeId: string };

/** The result of extracting+validating one AI reply's proposed operations. */
export type AiWorkflowEditResult =
  | { readonly kind: 'none' } // the reply had no operations block at all - an ordinary question/explanation turn.
  | { readonly kind: 'invalid'; readonly errors: readonly string[] } // a block was present but failed validation - nothing is applied.
  | { readonly kind: 'applicable'; readonly actions: readonly GraphAction[]; readonly summary: string };

const VALID_CONDITION_TYPES: readonly EdgeConditionType[] = ['Always', 'OnSuccess', 'OnFailure'];

/**
 * Extracts the fenced ```workflow-operations block from an assistant reply, if any.
 * @param replyText The assistant's full reply text, prose and all.
 * @returns The block's raw JSON content, or null if no such block is present.
 */
function extractOperationsBlockJson(replyText: string): string | null {
  const pattern = new RegExp('```' + OPERATIONS_BLOCK_LANGUAGE_TAG + '\\s*([\\s\\S]*?)```', 'i');
  const match = pattern.exec(replyText);
  return match ? match[1].trim() : null;
}

/** Generates a node/edge id guaranteed not to collide with `existingIds`, derived from `base`. */
export function generateCollisionFreeId(existingIds: ReadonlySet<string>, base: string): string {
  const safeBase = base.replace(/[^a-zA-Z0-9_]/g, '_') || 'node';
  if (!existingIds.has(safeBase)) {
    return safeBase;
  }
  let n = 2;
  let candidate = `${safeBase}_${n}`;
  while (existingIds.has(candidate)) {
    n += 1;
    candidate = `${safeBase}_${n}`;
  }
  return candidate;
}

/** The result of extracting the raw operations array from a reply, before any graph-aware validation. */
export type AiOperationsExtraction =
  | { readonly kind: 'none' }
  | { readonly kind: 'invalid'; readonly errors: readonly string[] }
  | { readonly kind: 'operations'; readonly operations: readonly AiGraphOperation[] };

/**
 * Extracts and shape-checks (JSON + "is an array") the operations block of an assistant reply,
 * without validating the operations against any graph. Split out of parseAiWorkflowEditBlock so
 * the chat panel's preview card can hold the individual operations, let the user deselect some,
 * and re-run validateAiOperations on the chosen subset.
 */
export function extractAiOperations(replyText: string): AiOperationsExtraction {
  const blockJson = extractOperationsBlockJson(replyText);
  if (blockJson === null) {
    return { kind: 'none' };
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(blockJson);
  } catch {
    return { kind: 'invalid', errors: ['The proposed changes were not valid JSON, so nothing was applied.'] };
  }

  if (!Array.isArray(parsed)) {
    return { kind: 'invalid', errors: ['The proposed changes must be a JSON array of operations.'] };
  }

  return { kind: 'operations', operations: parsed as AiGraphOperation[] };
}

/**
 * Parses and validates an assistant reply's proposed workflow edits: extractAiOperations followed
 * by validateAiOperations over the whole batch. Behavior is unchanged from before the preview
 * flow existed; see validateAiOperations for the validation steps.
 */
export function parseAiWorkflowEditBlock(replyText: string, graph: WorkflowGraph, nodeTypes: NodeTypeRegistry): AiWorkflowEditResult {
  const extraction = extractAiOperations(replyText);
  if (extraction.kind !== 'operations') {
    return extraction;
  }
  return validateAiOperations(extraction.operations, graph, nodeTypes);
}

/**
 * Validates a list of operations against the live graph/registry and translates them to GraphActions.
 *
 * Steps:
 * 1. Walk every operation in order, maintaining a running set of "ids known so far" (pre-existing
 *    graph ids, plus ids added earlier in this same batch) - an operation referencing an unknown
 *    id, an unknown nodeType, or a malformed shape adds to an error list rather than throwing.
 * 2. If ANY operation failed, return every collected error and apply NOTHING - a half-valid batch
 *    is never partially applied, so the graph can never end up in a confusing in-between state
 *    because the model got one operation out of ten wrong.
 * 3. Run the global reachability check (every node this batch adds must be reachable from start).
 * 4. On success, return the equivalent GraphAction list (ready for a single APPLY_BATCH dispatch)
 *    plus a short, human-readable summary of what changed.
 *
 * @param operations The operations to validate - the full proposal, or the user's selected subset.
 * @param operationLabels Optional 1-based labels for error messages, parallel to `operations`. A
 * subset passes each operation's position in the ORIGINAL proposal so "Operation 3" in an error
 * still matches the numbering the preview card shows the user.
 */
export function validateAiOperations(
  operations: readonly AiGraphOperation[],
  graph: WorkflowGraph,
  nodeTypes: NodeTypeRegistry,
  operationLabels?: readonly number[],
): AiWorkflowEditResult {
  const parsed: unknown[] = [...operations];
  const labelOf = (index: number): number => operationLabels?.[index] ?? index + 1;

  const errors: string[] = [];
  const actions: GraphAction[] = [];
  const knownNodeIds = new Set(graph.nodes.map((n) => n.nodeId));
  const knownEdgeIds = new Set(graph.edges.map((e) => e.edgeId));
  const idRemap = new Map<string, string>(); // model-proposed nodeId -> actually-applied nodeId, for collisions only
  const addedNodeIds = new Set<string>(); // every nodeId this batch adds (as actually applied, post-collision-remap) - used by the reachability check below
  const addedCount = { nodes: 0, edges: 0 };
  let updatedCount = 0;
  let removedCount = 0;

  /**
   * Checks an operation's properties before they reach the graph. Model output is untrusted, and
   * the graph model holds only strings, so a number here would crash the validator during render.
   * The same rule graphImport.ts applies to imported JSON.
   */
  function readProperties(properties: unknown, opIndex: number): Record<string, string> | null {
    if (properties === undefined) return {};
    if (typeof properties !== 'object' || properties === null || Array.isArray(properties)) {
      errors.push(`Operation ${labelOf(opIndex)}: "properties" must be an object of text values.`);
      return null;
    }
    const result: Record<string, string> = {};
    for (const [key, value] of Object.entries(properties)) {
      if (key === '__proto__' || key === 'constructor' || key === 'prototype' || typeof value !== 'string') {
        errors.push(`Operation ${labelOf(opIndex)}: property "${key}" must have a text value.`);
        return null;
      }
      result[key] = value;
    }
    return result;
  }

  /** Maps a node id from the proposal to the one actually applied (an added node may have been renamed to avoid a collision), recording an error if it doesn't exist. */
  function resolveNodeId(rawId: string, opIndex: number, field: string): string | null {
    const resolved = idRemap.get(rawId) ?? rawId;
    if (!knownNodeIds.has(resolved)) {
      errors.push(`Operation ${labelOf(opIndex)}: "${field}" references node "${rawId}", which doesn't exist yet.`);
      return null;
    }
    return resolved;
  }

  (parsed as unknown[]).forEach((raw, index) => {
    if (typeof raw !== 'object' || raw === null || !('op' in raw)) {
      errors.push(`Operation ${labelOf(index)}: not a valid operation object.`);
      return;
    }
    const operation = raw as AiGraphOperation;

    switch (operation.op) {
      case 'add_node': {
        if (!operation.nodeType || !nodeTypes.has(operation.nodeType)) {
          errors.push(`Operation ${labelOf(index)}: unknown node type "${operation.nodeType}".`);
          return;
        }
        if (!operation.nodeId || typeof operation.nodeId !== 'string') {
          errors.push(`Operation ${labelOf(index)}: "add_node" requires a nodeId.`);
          return;
        }
        const addProperties = readProperties(operation.properties, index);
        if (addProperties === null) return;
        const appliedId = knownNodeIds.has(operation.nodeId) ? generateCollisionFreeId(knownNodeIds, operation.nodeId) : operation.nodeId;
        idRemap.set(operation.nodeId, appliedId);
        knownNodeIds.add(appliedId);
        addedNodeIds.add(appliedId);
        const node: GraphNode = {
          nodeId: appliedId,
          nodeType: operation.nodeType,
          displayName: operation.displayName,
          properties: addProperties,
        };
        actions.push({ type: 'ADD_NODE', node });
        addedCount.nodes += 1;
        return;
      }

      case 'add_edge': {
        const fromId = resolveNodeId(operation.fromNodeId, index, 'fromNodeId');
        const toId = resolveNodeId(operation.toNodeId, index, 'toNodeId');
        if (fromId === null || toId === null) return;

        const conditionType: EdgeConditionType =
          operation.conditionType && (VALID_CONDITION_TYPES as readonly string[]).includes(operation.conditionType)
            ? (operation.conditionType as EdgeConditionType)
            : 'Always';

        const edgeId =
          operation.edgeId && !knownEdgeIds.has(operation.edgeId)
            ? operation.edgeId
            : generateCollisionFreeId(knownEdgeIds, `e_${fromId}_${toId}`);
        knownEdgeIds.add(edgeId);

        const edge: GraphEdge = { edgeId, fromNodeId: fromId, toNodeId: toId, conditionType };
        actions.push({ type: 'ADD_EDGE', edge });
        addedCount.edges += 1;
        return;
      }

      case 'update_node': {
        const nodeId = resolveNodeId(operation.nodeId, index, 'nodeId');
        if (nodeId === null) return;
        const updateProperties = readProperties(operation.properties, index);
        if (updateProperties === null) return;
        actions.push({
          type: 'UPDATE_NODE_PROPERTIES',
          nodeId,
          properties: updateProperties,
          displayName: operation.displayName,
        });
        updatedCount += 1;
        return;
      }

      case 'remove_node': {
        const nodeId = resolveNodeId(operation.nodeId, index, 'nodeId');
        if (nodeId === null) return;
        actions.push({ type: 'REMOVE_NODE', nodeId });
        knownNodeIds.delete(nodeId);
        addedNodeIds.delete(nodeId); // added then removed within the same batch - no longer this batch's concern
        removedCount += 1;
        return;
      }

      case 'remove_edge': {
        const resolvedEdgeId = operation.edgeId;
        if (!knownEdgeIds.has(resolvedEdgeId)) {
          errors.push(`Operation ${labelOf(index)}: "edgeId" references edge "${resolvedEdgeId}", which doesn't exist.`);
          return;
        }
        actions.push({ type: 'REMOVE_EDGE', edgeId: resolvedEdgeId });
        knownEdgeIds.delete(resolvedEdgeId);
        removedCount += 1;
        return;
      }

      case 'set_start_node': {
        const nodeId = resolveNodeId(operation.nodeId, index, 'nodeId');
        if (nodeId === null) return;
        actions.push({ type: 'SET_START_NODE', nodeId });
        return;
      }

      default: {
        errors.push(`Operation ${labelOf(index)}: unknown op "${(operation as { op?: unknown }).op}".`);
      }
    }
  });

  if (errors.length > 0) {
    return { kind: 'invalid', errors };
  }

  // Added 2026-11-01: discovered live that a model can build a structurally VALID batch (every id
  // resolves, every nodeType is real) that still leaves its own new nodes unreachable from the
  // graph's start node - e.g. chaining five new nodes to each other but never wiring the first one
  // back to the existing "start". Every per-operation check above is local (does this id exist?);
  // this is the one GLOBAL check: fold the whole batch over the live graph via the exact same
  // applyGraphEdit the real history reducer uses, then BFS from the resulting startNodeId. Scoped
  // to only the nodes THIS batch added - an unrelated, pre-existing disconnected node elsewhere in
  // the graph (e.g. from Studio's own "Add disconnected node" flow) is not this operation's concern
  // and must not block it.
  if (addedNodeIds.size > 0) {
    const resultGraph = actions.reduce(
      (g, action) => applyGraphEdit(g, action as Exclude<GraphAction, { type: 'LOAD_GRAPH' | 'UNDO' | 'REDO' | 'APPLY_BATCH' }>),
      graph,
    );
    const edgesByFrom = new Map<string, string[]>();
    for (const edge of resultGraph.edges) {
      const list = edgesByFrom.get(edge.fromNodeId);
      if (list) list.push(edge.toNodeId);
      else edgesByFrom.set(edge.fromNodeId, [edge.toNodeId]);
    }
    const reachable = new Set<string>([resultGraph.startNodeId]);
    const queue = [resultGraph.startNodeId];
    while (queue.length > 0) {
      const current = queue.pop()!;
      for (const next of edgesByFrom.get(current) ?? []) {
        if (!reachable.has(next)) {
          reachable.add(next);
          queue.push(next);
        }
      }
    }
    const unreachableNewNodes = Array.from(addedNodeIds).filter((id) => !reachable.has(id));
    if (unreachableNewNodes.length > 0) {
      return {
        kind: 'invalid',
        errors: [
          `This change would add ${unreachableNewNodes.length === 1 ? 'a node' : 'nodes'} ` +
            `(${unreachableNewNodes.join(', ')}) with no path from the start node - connect ` +
            `${unreachableNewNodes.length === 1 ? 'it' : 'them'} with an edge (directly or through ` +
            'another node already on the path from start) before this can be applied.',
        ],
      };
    }
  }

  const parts: string[] = [];
  if (addedCount.nodes > 0) parts.push(`${addedCount.nodes} node${addedCount.nodes === 1 ? '' : 's'}`);
  if (addedCount.edges > 0) parts.push(`${addedCount.edges} edge${addedCount.edges === 1 ? '' : 's'}`);
  if (updatedCount > 0) parts.push(`${updatedCount} update${updatedCount === 1 ? '' : 's'}`);
  if (removedCount > 0) parts.push(`${removedCount} removal${removedCount === 1 ? '' : 's'}`);
  const summary = parts.length > 0 ? `Applied: ${parts.join(', ')}.` : 'Applied (no graph changes in this batch).';

  return { kind: 'applicable', actions, summary };
}

/** Renders one JsonSchemaProperty as "Key (required): type one of [...]" for describeNodeTypesForPrompt's own per-role groupings below. */
function describeField(key: string, prop: { readonly required?: boolean; readonly bindable?: boolean; readonly type: string; readonly enumValues?: readonly string[] }): string {
  return `${key}${prop.required ? ' (required)' : ''}${prop.bindable ? ' (bindable)' : ''}: ${prop.type}${prop.enumValues ? ` one of [${prop.enumValues.join(', ')}]` : ''}`;
}

/**
 * Builds the compact "available node types" description the system prompt embeds, generated live
 * from the registry (never hardcoded - see registry.ts's own OCP note: a new node type needs no
 * change here).
 *
 * Steps:
 * 1. For each registered node type, split its getPropertySchema() entries by their declared
 *    `role` into "inputs" (per-run data the node acts on) and "config" (fixed, authored-once
 *    settings) - the whole point of tagging `role` on every property (see
 *    INodeTypeDefinition.ts's own doc comment) is so the model can tell an author which fields
 *    it should treat as this node's data contract versus its fixed configuration.
 * 2. If the node type declares `getOutputSchema()`, append an "outputs" section describing what
 *    it produces - authoring-time documentation only (see getOutputSchema's own doc comment); no
 *    execution engine wires these to anything today, but naming them lets the model explain to
 *    the author what a node will hand back once a real engine exists.
 * 3. Join every node type's one-line description, one per line, so the whole catalog fits
 *    compactly in the system prompt.
 */
export function describeNodeTypesForPrompt(nodeTypes: NodeTypeRegistry): string {
  return Array.from(nodeTypes.values())
    .map((def) => {
      const schema = def.getPropertySchema();
      const entries = Object.entries(schema);
      const inputEntries = entries.filter(([, prop]) => prop.role === 'input');
      const configEntries = entries.filter(([, prop]) => prop.role === 'config');

      const inputsPart = inputEntries.length > 0 ? `inputs: ${inputEntries.map(([key, prop]) => describeField(key, prop)).join('; ')}` : null;
      const configPart = configEntries.length > 0 ? `config: ${configEntries.map(([key, prop]) => describeField(key, prop)).join('; ')}` : null;
      const sections = [inputsPart, configPart].filter((s): s is string => s !== null);
      const propsDescription = sections.length > 0 ? sections.join(' — ') : 'no properties';

      const outputSchema = def.getOutputSchema?.();
      const outputEntries = outputSchema ? Object.entries(outputSchema) : [];
      const outputsPart = outputEntries.length > 0 ? ` — outputs: ${outputEntries.map(([key, prop]) => describeField(key, prop)).join('; ')}` : '';

      return `- "${def.typeId}" (${def.category}) "${def.displayName}" - ${propsDescription}${outputsPart}`;
    })
    .join('\n');
}
