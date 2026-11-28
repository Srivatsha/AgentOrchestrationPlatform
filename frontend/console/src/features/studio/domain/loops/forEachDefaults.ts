// File: forEachDefaults.ts
// What a For Each can know about the step before it, so Studio can fill in a sensible "Max items" and warn when the
// cap is lower than what the previous step can hand over. Today only a Read table step states how many items it can
// return (its Max rows, at most 500, which is also the For Each ceiling); every other step leaves the platform
// default of 50. Nothing is saved from here: callers turn the answer into an ordinary property update, so undo and
// the saved graph format are untouched.

import type { GraphNode, WorkflowGraph } from '../types';
import { FOR_EACH_DEFAULT_MAX_ITEMS, FOR_EACH_MAX_ITEMS_CEILING, FOR_EACH_TYPE_ID } from '../nodeTypes/forEachNodeType';
import { READ_TABLE_KEYS, READ_TABLE_TYPE_ID } from '../nodeTypes/readTableNodeType';
import { deriveLoopMemberships } from './loopMembership';

/** The Read table default for Max rows when the property is empty (matches its schema). */
const READ_TABLE_DEFAULT_MAX_ROWS = 500;

/**
 * The step that feeds a For Each: the single node that has an edge into it from outside its own body.
 * @param graph The workflow graph.
 * @param loopNodeId The loop.foreach node.
 * @returns The feeding node, or null when there is none or more than one (then nothing can be assumed).
 * @remarks Steps: take every edge into the loop; ignore the loop-backs (edges from the loop's own body steps); keep one node only when exactly one distinct node remains.
 */
export function previousStepOf(graph: WorkflowGraph, loopNodeId: string): GraphNode | null {
  const membership = deriveLoopMemberships(graph).find((m) => m.loopNodeId === loopNodeId);
  const body = new Set(membership?.memberIds ?? []);
  const sources = new Set(graph.edges.filter((e) => e.toNodeId === loopNodeId && e.fromNodeId !== loopNodeId && !body.has(e.fromNodeId)).map((e) => e.fromNodeId));
  if (sources.size !== 1) return null;
  const only = Array.from(sources)[0];
  return graph.nodes.find((n) => n.nodeId === only) ?? null;
}

/**
 * How many items the previous step can return, when it says so.
 * @param previous The step before the For Each, or null.
 * @returns A Read table's Max rows (empty means its default 500) capped at the For Each ceiling; null for any other step or an unreadable value.
 * @remarks Steps: only file.read_table states a row limit; read MaxRows as a whole number of at least 1; cap at 500.
 */
export function itemsAvailableFrom(previous: GraphNode | null): number | null {
  if (!previous || previous.nodeType !== READ_TABLE_TYPE_ID) return null;
  const raw = (previous.properties[READ_TABLE_KEYS.maxRows] ?? '').trim();
  if (raw === '') return READ_TABLE_DEFAULT_MAX_ROWS;
  const value = Number(raw);
  if (!Number.isInteger(value) || value < 1) return null;
  return Math.min(value, FOR_EACH_MAX_ITEMS_CEILING);
}

/** The Max items a For Each effectively has: its own value when it is a valid whole number, else the platform default of 50. */
export function effectiveMaxItems(loop: GraphNode): number {
  const raw = (loop.properties['MaxItems'] ?? '').trim();
  const value = Number(raw);
  return raw !== '' && Number.isInteger(value) && value >= 1 ? value : FOR_EACH_DEFAULT_MAX_ITEMS;
}

/**
 * The property update that gives a For Each its default Max items from the previous step, or null when nothing should change.
 * @param graph The workflow graph that already contains the For Each and its incoming edge.
 * @param loopNodeId The loop.foreach node.
 * @returns `{ MaxItems }` to apply with UPDATE_NODE_PROPERTIES, or null.
 * @remarks
 * Steps:
 * 1. Only a loop.foreach whose Source is the previous step (the default) is touched.
 * 2. A value the author set is never overwritten: only an empty value, or the platform default of 50 (what a new For Each carries), counts as untouched. An author who types 50 on purpose and then changes the step before it will see it follow the new step; this is the one limit of telling the two apart.
 * 3. The new value is what the previous step can return (see {@link itemsAvailableFrom}); no answer means the value stays as it is.
 */
export function maxItemsDefaultFor(graph: WorkflowGraph, loopNodeId: string): { MaxItems: string } | null {
  const loop = graph.nodes.find((n) => n.nodeId === loopNodeId);
  if (!loop || loop.nodeType !== FOR_EACH_TYPE_ID) return null;
  const source = (loop.properties['Source'] ?? '').trim();
  if (source !== '' && source !== 'previous') return null;
  const current = (loop.properties['MaxItems'] ?? '').trim();
  if (current !== '' && current !== String(FOR_EACH_DEFAULT_MAX_ITEMS)) return null;
  const available = itemsAvailableFrom(previousStepOf(graph, loopNodeId));
  if (available === null || String(available) === current) return null;
  return { MaxItems: String(available) };
}
