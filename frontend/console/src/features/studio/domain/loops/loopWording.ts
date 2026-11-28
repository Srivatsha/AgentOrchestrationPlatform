// File: loopWording.ts
// The plain words a For Each frame and its three lines use, taken from what is being looped over: "each row",
// "next row" and "after all rows" when the step before is a Read table, "each item", "next item" and
// "after all items" otherwise. Display only; the saved graph keeps its edge conditions.

import type { WorkflowGraph } from '../types';
import { FOR_EACH_DEFAULT_MAX_ITEMS, FOR_EACH_TYPE_ID } from '../nodeTypes/forEachNodeType';
import { effectiveMaxItems, previousStepOf } from './forEachDefaults';
import { READ_TABLE_TYPE_ID } from '../nodeTypes/readTableNodeType';

/** The words for one For Each. */
export interface LoopWords {
  /** "row" or "item". */
  readonly unit: 'row' | 'item';
  /** Label of the line into the body ("each row"). */
  readonly each: string;
  /** Label of the line back from the last body step ("next row"). */
  readonly next: string;
  /** Label of the line leaving the loop ("after all rows"). */
  readonly after: string;
  /** Header title ("For each row"). */
  readonly title: string;
  /** Header subtitle ("rows from Read attachment, up to 500, one at a time"). */
  readonly subtitle: string;
  /** The chip that names what each repetition holds. */
  readonly chip: string;
}

/**
 * Builds the words for a For Each from the graph.
 * @param graph The workflow graph.
 * @param loopNodeId The loop.foreach node (a node of another type gets the plain item words).
 * @returns The labels, title, subtitle and chip.
 * @remarks
 * Steps:
 * 1. Rows when the step before the loop is a Read table, items otherwise.
 * 2. The subtitle names the source: the previous step's name, "the run input" when Source is input, or "the previous step" when no single step feeds the loop; then the cap (the loop's Max items, or 50 when unset) and "one at a time".
 */
export function loopWordsFor(graph: WorkflowGraph, loopNodeId: string): LoopWords {
  const loop = graph.nodes.find((n) => n.nodeId === loopNodeId && n.nodeType === FOR_EACH_TYPE_ID);
  const previous = loop ? previousStepOf(graph, loopNodeId) : null;
  const input = (loop?.properties['Source'] ?? '').trim() === 'input';
  const unit: 'row' | 'item' = !input && previous?.nodeType === READ_TABLE_TYPE_ID ? 'row' : 'item';
  const plural = unit === 'row' ? 'rows' : 'items';
  const sourceName = input ? 'the run input' : previous ? previous.displayName?.trim() || previous.nodeId : 'the previous step';
  const cap = loop ? effectiveMaxItems(loop) : FOR_EACH_DEFAULT_MAX_ITEMS;
  return {
    unit,
    each: `each ${unit}`,
    next: `next ${unit}`,
    after: `after all ${plural}`,
    title: `For each ${unit}`,
    subtitle: `${plural} from ${sourceName}, up to ${cap}, one at a time`,
    chip: '{{item}}',
  };
}
