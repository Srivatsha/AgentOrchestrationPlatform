// File: forEachNodeType.ts
// The "loop.foreach" node type: runs a body once per element of a collection. Decision-based
// cycles already cover "repeat until"; this covers "for every item". At runtime
// (WorkflowOrchestration.ControlFlow.cs, ExecuteForEachAsync) the Agent Runner reads a JSON array
// from a simple property path - deliberately not an expression language, a later data-mapping
// feature owns anything richer - and walks the body for each item, sequentially.
//
// EDGE CONVENTION (the contract authors and the runner share):
//   * The ONE OnSuccess edge out of the node is the BODY entry. The body's last node loops back to
//     this node with an ordinary edge, which ends that iteration.
//   * An Always edge is what runs AFTER the loop. An OnFailure edge handles a failed loop.
//   * Use OnSuccess (not Always) on the body's loop-back edge if a failing step should stop the loop:
//     an Always edge carries on regardless of the previous node's outcome, as everywhere else.
//   * Each iteration's first node receives {"item": <value>, "index": i, "count": n} (plus the item's
//     own top-level fields when it is an object). The node's output is {"count": n, "items": [...]}
//     holding each iteration's final output.
//   * A collection larger than MaxItems (default 50, ceiling 500) FAILS the node - it is never
//     silently truncated.
//
// The loop-back edge makes a graph cycle. cycleExitRule.ts exempts cycles that contain a
// loop.foreach node, because MaxItems is its explicit, enforced bound.

import type { GraphNode, ValidationIssue, WorkflowGraph } from '../types';
import type { INodeTypeDefinition, JsonSchema } from './INodeTypeDefinition';
import { canReach, outgoingEdges } from './graphQueries';
import { validateAgainstSchema } from './schemaValidation';

/** Must match ControlNodeTypes.ForEach in the Agent Runner. */
export const FOR_EACH_TYPE_ID = 'loop.foreach';

/** Hard ceiling on MaxItems (ForEachNodeOptions.MaxItemsCeiling). */
export const FOR_EACH_MAX_ITEMS_CEILING = 500;

/** Default cap when MaxItems is not set (ForEachNodeOptions.DefaultMaxItems). */
export const FOR_EACH_DEFAULT_MAX_ITEMS = 50;

const schema: JsonSchema = {
  Source: {
    type: 'enum',
    title: 'Collection source',
    default: 'previous',
    role: 'config',
    enumValues: ['previous', 'input'],
    description: "'previous' reads the preceding node's output; 'input' reads the workflow run's input payload.",
  },
  Path: {
    type: 'string',
    title: 'Collection path',
    role: 'input',
    description: 'Dotted path to the array inside the source JSON, e.g. orders or result.items[0].lines. Empty means the source itself is the array.',
  },
  MaxItems: {
    type: 'number',
    title: 'Max items',
    default: String(FOR_EACH_DEFAULT_MAX_ITEMS),
    role: 'config',
    description: `Safety cap (1-${FOR_EACH_MAX_ITEMS_CEILING}). A larger collection fails the node instead of being truncated.`,
  },
};

/** What a for-each produces once every iteration is done (authoring-time documentation only). */
const outputSchema: JsonSchema = {
  count: { type: 'number', title: 'Iterations run', role: 'output' },
  items: { type: 'string', title: "Each iteration's final output (array)", role: 'output' },
};

/** Reads MaxItems as a positive integer, or null when absent/invalid. */
export function forEachMaxItems(node: GraphNode): number | null {
  const raw = node.properties['MaxItems'];
  if (raw === undefined || raw.trim() === '') return null;
  const value = Number(raw);
  return Number.isInteger(value) && value >= 1 && value <= FOR_EACH_MAX_ITEMS_CEILING ? value : null;
}

/** The "loop.foreach" node type definition. */
export const forEachNodeType: INodeTypeDefinition = {
  typeId: FOR_EACH_TYPE_ID,
  category: 'control',
  paletteGroup: 'Flow control',
  glyph: 'loop',
  displayName: 'For Each',
  subLabel: 'Loop over a collection',
  /** Exposes Source/Path/MaxItems to the property editor and schema validation. */
  getPropertySchema: () => schema,
  /** Documents the {count, items} result the node produces. */
  getOutputSchema: () => outputSchema,
  /**
   * Validates a for-each against the edge convention above.
   *
   * Steps:
   * 1. Generic schema check (Source in the allowed set).
   * 2. MaxItems, if given, must be a whole number in 1..500.
   * 3. Exactly one OnSuccess edge (the body): none means nothing to iterate; two is ambiguous.
   * 4. Warn if the body cannot reach the loop node again (the iteration then ends at a terminal or
   *    dead end - legal, but usually a forgotten loop-back edge), and if more than one Always edge
   *    leaves the node (only the first is the after-loop route).
   */
  validate(node: GraphNode, graph: WorkflowGraph): ValidationIssue[] {
    const issues = validateAgainstSchema(node, schema, FOR_EACH_TYPE_ID);

    const rawMax = node.properties['MaxItems'];
    if (rawMax !== undefined && rawMax.trim() !== '' && forEachMaxItems(node) === null) {
      issues.push({
        severity: 'blocking',
        code: 'FOREACH_MAX_ITEMS_INVALID',
        message: `For-each "${node.nodeId}" MaxItems must be a whole number between 1 and ${FOR_EACH_MAX_ITEMS_CEILING}.`,
        nodeId: node.nodeId,
      });
    }

    const outgoing = outgoingEdges(graph, node.nodeId);
    const bodyEdges = outgoing.filter((e) => e.conditionType === 'OnSuccess');

    if (bodyEdges.length === 0) {
      issues.push({
        severity: 'blocking',
        code: 'FOREACH_NEEDS_BODY',
        message: `For-each "${node.nodeId}" has no loop body: add an OnSuccess edge to the first node to run for each item.`,
        nodeId: node.nodeId,
      });
    } else if (bodyEdges.length > 1) {
      issues.push({
        severity: 'blocking',
        code: 'FOREACH_MULTIPLE_BODY_EDGES',
        message: `For-each "${node.nodeId}" has ${bodyEdges.length} OnSuccess edges; exactly one marks the loop body. Use an Always edge for the step after the loop.`,
        nodeId: node.nodeId,
      });
    } else if (!canReach(graph, bodyEdges[0].toNodeId, node.nodeId) && bodyEdges[0].toNodeId !== node.nodeId) {
      issues.push({
        severity: 'warning',
        code: 'FOREACH_BODY_NO_LOOPBACK',
        message: `The body of for-each "${node.nodeId}" never loops back to it, so each iteration just ends where the body ends. Add an edge from the last body step back to "${node.nodeId}".`,
        nodeId: node.nodeId,
      });
    }

    if (outgoing.filter((e) => e.conditionType === 'Always').length > 1) {
      issues.push({
        severity: 'warning',
        code: 'FOREACH_MULTIPLE_AFTER_EDGES',
        message: `For-each "${node.nodeId}" has more than one Always edge; only the first is followed after the loop.`,
        nodeId: node.nodeId,
      });
    }

    return issues;
  },
};
