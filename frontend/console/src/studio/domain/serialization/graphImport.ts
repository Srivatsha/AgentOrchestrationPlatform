// File: graphImport.ts
// Parses and validates an imported workflow JSON document. The text is UNTRUSTED (pasted or loaded from
// a file of unknown origin), so this module: only ever calls JSON.parse (never eval / Function / dynamic
// import); caps size and element counts before doing any work; accepts only plain strings in the places
// the wire shape has strings; refuses prototype-polluting keys; rebuilds fresh objects instead of
// keeping parsed ones; and reports EVERY problem with a human-readable message rather than throwing.
// It checks shape and node types only - semantic checks (cycles, required properties) are the job of
// GraphValidator, whose findings show up in the Validation panel once the graph is on the canvas.

import type { EdgeConditionType, GraphEdge, GraphNode, WorkflowGraph } from '../types';

/** Largest accepted import, in UTF-16 code units (about 512 KB of text). */
export const MAX_IMPORT_CHARS = 512 * 1024;
/** Most nodes an import may contain. */
export const MAX_IMPORT_NODES = 500;
/** Most edges an import may contain. */
export const MAX_IMPORT_EDGES = 2000;
/** Longest accepted id / type / display name / property key. */
const MAX_ID_LENGTH = 200;
/** Longest accepted property value. */
const MAX_PROPERTY_VALUE_LENGTH = 20_000;

const CONDITIONS: ReadonlySet<string> = new Set<EdgeConditionType>(['Always', 'OnSuccess', 'OnFailure']);
const FORBIDDEN_KEYS: ReadonlySet<string> = new Set(['__proto__', 'constructor', 'prototype']);

/** Result of an import attempt. */
export type GraphImportResult = { readonly ok: true; readonly graph: WorkflowGraph } | { readonly ok: false; readonly errors: readonly string[] };

/** True only for a real object: arrays and null are also typeof "object", and imported text is untrusted. */
function isPlainObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/**
 * Validates `text` as an exported workflow.
 *
 * Steps:
 * 1. Reject empty or oversized text before parsing.
 * 2. JSON.parse (syntax errors become a message).
 * 3. Check top-level shape, then each node (id, known type, string-only properties) and each edge
 *    (unique id, valid condition, endpoints that exist), collecting all errors up to a cap.
 * 4. Require startNodeId to name a node.
 * @param text The raw imported text.
 * @param knownNodeTypeIds The node type ids the registry knows; anything else is rejected.
 */
export function parseGraphImport(text: string, knownNodeTypeIds: ReadonlySet<string>): GraphImportResult {
  if (text.trim().length === 0) return { ok: false, errors: ['Nothing to import: the text is empty.'] };
  if (text.length > MAX_IMPORT_CHARS) {
    return { ok: false, errors: [`The file is too large to import (${Math.round(text.length / 1024)} KB; the limit is ${MAX_IMPORT_CHARS / 1024} KB).`] };
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch (err) {
    return { ok: false, errors: [`This is not valid JSON: ${err instanceof Error ? err.message : 'parse error'}.`] };
  }

  if (!isPlainObject(parsed)) return { ok: false, errors: ['The JSON must be an object with startNodeId, nodes and edges.'] };

  const errors: string[] = [];
  /** Records one problem, so an import reports them all at once. */
  const fail = (message: string): void => {
    if (errors.length < 20) errors.push(message);
  };

  const { startNodeId, nodes, edges } = parsed;
  if (typeof startNodeId !== 'string' || startNodeId.length === 0) fail('"startNodeId" must be a non-empty string.');
  if (!Array.isArray(nodes)) fail('"nodes" must be an array.');
  if (!Array.isArray(edges)) fail('"edges" must be an array.');
  if (errors.length > 0 || !Array.isArray(nodes) || !Array.isArray(edges)) return { ok: false, errors };

  if (nodes.length === 0) fail('The workflow has no nodes.');
  if (nodes.length > MAX_IMPORT_NODES) fail(`Too many nodes (${nodes.length}; the limit is ${MAX_IMPORT_NODES}).`);
  if (edges.length > MAX_IMPORT_EDGES) fail(`Too many edges (${edges.length}; the limit is ${MAX_IMPORT_EDGES}).`);
  if (errors.length > 0) return { ok: false, errors };

  const outNodes: GraphNode[] = [];
  const nodeIds = new Set<string>();
  nodes.forEach((raw, i) => {
    const label = `Node #${i + 1}`;
    if (!isPlainObject(raw)) return fail(`${label} is not an object.`);
    const { nodeId, nodeType, displayName, properties } = raw;
    if (typeof nodeId !== 'string' || nodeId.length === 0 || nodeId.length > MAX_ID_LENGTH || FORBIDDEN_KEYS.has(nodeId)) return fail(`${label} has an invalid "nodeId".`);
    if (nodeIds.has(nodeId)) return fail(`Duplicate node id "${nodeId}".`);
    nodeIds.add(nodeId);
    if (typeof nodeType !== 'string' || !knownNodeTypeIds.has(nodeType)) {
      return fail(`Node "${nodeId}" has an unknown type "${typeof nodeType === 'string' ? nodeType.slice(0, 60) : String(nodeType)}".`);
    }
    if (displayName !== undefined && displayName !== null && (typeof displayName !== 'string' || displayName.length > MAX_ID_LENGTH)) {
      return fail(`Node "${nodeId}" has an invalid "displayName".`);
    }
    const props: Record<string, string> = {};
    if (properties !== undefined && properties !== null) {
      if (!isPlainObject(properties)) return fail(`Node "${nodeId}": "properties" must be an object of strings.`);
      for (const [key, value] of Object.entries(properties)) {
        if (FORBIDDEN_KEYS.has(key) || key.length > MAX_ID_LENGTH) return fail(`Node "${nodeId}" has a disallowed property name "${key.slice(0, 40)}".`);
        if (typeof value !== 'string') return fail(`Node "${nodeId}": property "${key}" must be a string.`);
        if (value.length > MAX_PROPERTY_VALUE_LENGTH) return fail(`Node "${nodeId}": property "${key}" is too long.`);
        props[key] = value;
      }
    }
    outNodes.push({ nodeId, nodeType, displayName: typeof displayName === 'string' ? displayName : undefined, properties: props });
  });

  const outEdges: GraphEdge[] = [];
  const edgeIds = new Set<string>();
  edges.forEach((raw, i) => {
    const label = `Edge #${i + 1}`;
    if (!isPlainObject(raw)) return fail(`${label} is not an object.`);
    const { edgeId, fromNodeId, toNodeId, conditionType } = raw;
    if (typeof edgeId !== 'string' || edgeId.length === 0 || edgeId.length > MAX_ID_LENGTH) return fail(`${label} has an invalid "edgeId".`);
    if (edgeIds.has(edgeId)) return fail(`Duplicate edge id "${edgeId}".`);
    edgeIds.add(edgeId);
    if (typeof fromNodeId !== 'string' || !nodeIds.has(fromNodeId)) return fail(`Edge "${edgeId}" starts at a node that does not exist.`);
    if (typeof toNodeId !== 'string' || !nodeIds.has(toNodeId)) return fail(`Edge "${edgeId}" ends at a node that does not exist.`);
    if (typeof conditionType !== 'string' || !CONDITIONS.has(conditionType)) return fail(`Edge "${edgeId}" has an unknown condition (use Always, OnSuccess or OnFailure).`);
    outEdges.push({ edgeId, fromNodeId, toNodeId, conditionType: conditionType as EdgeConditionType });
  });

  if (typeof startNodeId === 'string' && !nodeIds.has(startNodeId)) fail(`"startNodeId" ("${startNodeId.slice(0, 60)}") does not match any node.`);
  if (errors.length > 0) return { ok: false, errors };

  return { ok: true, graph: { startNodeId: startNodeId as string, nodes: outNodes, edges: outEdges } };
}
