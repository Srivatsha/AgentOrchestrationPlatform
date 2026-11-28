// File: bindingScope.ts
// "What can this node legitimately reference?" - the single answer shared by the insert-binding
// picker (so it offers only valid choices), the graph validator (so it flags invalid ones) and the
// dry-run simulator. One definition of reachability means the three can never disagree.
//
// A node's output is referenceable from node X only when the producer CAN REACH X by following edges:
// that is the only guarantee the producer may already have run on some path to X. Consequences:
//   * a sibling fork branch is NOT referenceable (neither reaches the other);
//   * nodes after the fork's join ARE (the join is reachable from every branch);
//   * inside a for-each body, body nodes can reach each other through the loop-back edge, and the
//     runner exposes the most recent iteration's output (last write wins).
// Reachability is necessary, not sufficient: a path through a decision's other branch may skip the
// producer, in which case the runner fails the node with "has not run yet" rather than substituting a blank.

import type { JsonSchema, INodeTypeDefinition } from '../nodeTypes/INodeTypeDefinition';
import { FOR_EACH_TYPE_ID } from '../nodeTypes/forEachNodeType';
import { canReach, outgoingEdges } from '../nodeTypes/graphQueries';
import type { NodeTypeRegistry } from '../nodeTypes/registry';
import { TERMINAL_TYPE_ID } from '../nodeTypes/terminalNodeType';
import type { GraphNode, WorkflowGraph } from '../types';
import { listOutputPaths, type AgentContracts } from './agentContracts';
import { READ_TABLE_KEYS, READ_TABLE_TYPE_ID } from '../nodeTypes/readTableNodeType';
import { parseColumnList, parseColumnTypes } from '../readTable/tableOptions';
import { loopsContaining, deriveLoopMemberships } from '../loops/loopMembership';
import { previousStepOf } from '../loops/forEachDefaults';
import type { BindingReference } from './bindingSyntax';
import type { SchemaPath } from './schemaPaths';

/** One output field a node type documents. */
export interface OutputField {
  /** The exact JSON property name the runner emits. */
  readonly key: string;
  readonly title: string;
  readonly type: string;
}

/** One upstream node whose output can be referenced. */
export interface OutputSource {
  readonly nodeId: string;
  readonly nodeType: string;
  readonly label: string;
  /** Documented fields; empty means "shape unknown" (the whole output can still be referenced). */
  readonly fields: readonly OutputField[];
  /**
   * Typed paths below `output.` when the output's schema is known (an agent step with a loaded pinned version, or a Map Data
   * node with an output schema): `status`, `result.total`, `artifacts[0].ref` ... Undefined means "use `fields`".
   */
  readonly paths?: readonly SchemaPath[];
}

/** Everything a node may reference. */
export interface AvailableBindings {
  readonly nodes: readonly OutputSource[];
  /** True when the node runs inside a for-each body, so item/index/count exist. */
  readonly inLoop: boolean;
  /**
   * Field names of the current loop item when the step before the innermost enclosing For Each is a Read table whose columns are
   * known (its "Columns to keep" list, else the names in its column types). Empty when unknown: the picker then offers `{{item}}` only.
   */
  readonly itemFields: readonly string[];
}

/** The documented output fields of one node (type-aware: transform.set describes its own fields). */
export function outputFieldsOf(node: GraphNode, definition: INodeTypeDefinition | undefined): OutputField[] {
  const schema: JsonSchema | undefined = definition?.getOutputSchema?.(node);
  return Object.entries(schema ?? {}).map(([key, prop]) => ({ key, title: prop.title, type: prop.type }));
}

/** True when `nodeId` runs inside the body of some loop.foreach (reachable from its body edge and able to loop back to it). */
export function isInsideForEachBody(graph: WorkflowGraph, nodeId: string): boolean {
  return graph.nodes
    .filter((n) => n.nodeType === FOR_EACH_TYPE_ID && n.nodeId !== nodeId)
    .some((loop) => {
      const body = outgoingEdges(graph, loop.nodeId).find((e) => e.conditionType === 'OnSuccess');
      if (!body) return false;
      const reachesFromBody = body.toNodeId === nodeId || canReach(graph, body.toNodeId, nodeId);
      return reachesFromBody && canReach(graph, nodeId, loop.nodeId);
    });
}

/**
 * The field names of the loop item a step sees, when they can be known.
 * @param graph The workflow graph.
 * @param nodeId The step that wants to use the item.
 * @returns Column names of the Read table that feeds the innermost For Each around `nodeId`; empty when there is no loop, the feeder is not a Read table, or no column is named.
 * @remarks Steps: find the innermost loop whose body holds the step; take the step before that loop; for a Read table read its Columns list, else the names in its column types; anything else is unknown and never an error.
 */
export function itemFieldsFor(graph: WorkflowGraph, nodeId: string): string[] {
  const innermost = loopsContaining(deriveLoopMemberships(graph), nodeId)[0];
  if (!innermost) return [];
  const previous = previousStepOf(graph, innermost);
  if (!previous || previous.nodeType !== READ_TABLE_TYPE_ID) return [];
  const kept = parseColumnList(previous.properties[READ_TABLE_KEYS.columns] ?? '');
  const names = kept.length > 0 ? kept : parseColumnTypes(previous.properties[READ_TABLE_KEYS.columnTypes] ?? '').map((r) => r.name);
  return Array.from(new Set(names.filter((n) => n !== '')));
}

/** Computes what `nodeId` may reference: upstream outputs (reachability, with typed paths where the schema is known) and whether item/index/count exist. */
export function computeAvailableBindings(graph: WorkflowGraph, nodeId: string, registry: NodeTypeRegistry, contracts?: AgentContracts): AvailableBindings {
  const nodes: OutputSource[] = graph.nodes
    .filter((n) => n.nodeId !== nodeId && n.nodeType !== TERMINAL_TYPE_ID && canReach(graph, n.nodeId, nodeId))
    .map((n) => {
      const definition = registry.get(n.nodeType);
      return {
        nodeId: n.nodeId,
        nodeType: n.nodeType,
        label: n.displayName?.trim() ? `${n.displayName} (${n.nodeId})` : n.nodeId,
        fields: outputFieldsOf(n, definition),
        paths: listOutputPaths(n, contracts),
      };
    });
  return { nodes, inLoop: isInsideForEachBody(graph, nodeId), itemFields: itemFieldsFor(graph, nodeId) };
}

/**
 * Checks one parsed reference made BY `node` against the graph. Returns a problem code and message, or
 * null when the reference is sound as far as the Studio can tell (asset existence is checked separately,
 * where the asset list is known; `input` has no schema to check).
 */
export function checkReference(
  graph: WorkflowGraph,
  registry: NodeTypeRegistry,
  node: GraphNode,
  reference: BindingReference,
): { code: string; message: string } | null {
  const where = `"${node.nodeId}"`;

  if (reference.root === 'item' || reference.root === 'index' || reference.root === 'count') {
    return isInsideForEachBody(graph, node.nodeId)
      ? null
      : { code: 'BINDING_ITEM_OUTSIDE_LOOP', message: `Node ${where} uses {{${reference.text}}}, which only exists inside the body of a For Each node.` };
  }

  if (reference.root !== 'node') return null;

  const target = graph.nodes.find((n) => n.nodeId === reference.id);
  if (!target) {
    return { code: 'BINDING_UNKNOWN_NODE', message: `Node ${where} references node "${reference.id}" in {{${reference.text}}}, but no such node exists.` };
  }
  if (target.nodeId === node.nodeId) {
    return { code: 'BINDING_SELF_REFERENCE', message: `Node ${where} references its own output in {{${reference.text}}}; a node cannot read what it has not produced yet.` };
  }
  if (!canReach(graph, target.nodeId, node.nodeId)) {
    return {
      code: 'BINDING_NODE_NOT_UPSTREAM',
      message: `Node ${where} references "${target.nodeId}" in {{${reference.text}}}, but "${target.nodeId}" has no path leading to ${where}, so it cannot have run first (a node on a parallel branch is not visible to its sibling).`,
    };
  }

  const first = reference.steps[0];
  const fields = outputFieldsOf(target, registry.get(target.nodeType));
  if (fields.length > 0 && first && 'name' in first && !fields.some((f) => f.key.toLowerCase() === first.name.toLowerCase())) {
    return {
      code: 'BINDING_UNKNOWN_FIELD',
      message: `Node ${where} references "${first.name}" in {{${reference.text}}}, but "${target.nodeId}" produces: ${fields.map((f) => f.key).join(', ')}.`,
    };
  }

  return null;
}
