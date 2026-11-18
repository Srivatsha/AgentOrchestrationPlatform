// File: aiEditPreview.ts
// Pure logic behind the chat panel's "preview before applying" card. An AI reply's operations are
// no longer applied the moment they validate; instead each one becomes a human-readable line with
// a checkbox, and the author applies all, a chosen subset, or none. This module owns (a) the
// wording of those lines and (b) re-validating an arbitrary subset with EXACTLY the same rules as
// the full batch (validateAiOperations, including the reachability check) - a subset can be
// invalid even when the whole batch was fine (e.g. keeping "Connect A -> B" but deselecting
// "Add node B"), and applying it must be impossible rather than silently producing a broken graph.
// No React, no network: independently testable.

import type { NodeTypeRegistry } from '../nodeTypes/registry';
import type { WorkflowGraph } from '../types';
import { validateAiOperations, type AiGraphOperation, type AiWorkflowEditResult } from './aiWorkflowEditParser';

/** The result of validating a user-chosen subset of a proposal. */
export type AiSelectionResult =
  | { readonly kind: 'empty' } // nothing is checked - nothing to apply, and no error to show either.
  | { readonly kind: 'invalid'; readonly errors: readonly string[] }
  | { readonly kind: 'ok'; readonly actions: Extract<AiWorkflowEditResult, { kind: 'applicable' }>['actions']; readonly summary: string };

/**
 * Re-validates the checked subset of `operations` against the LIVE graph.
 *
 * Steps:
 * 1. Keep operations whose index is in `selected`, in original order (order matters: later ops
 *    may reference nodes earlier ops add).
 * 2. If none remain, return `empty`.
 * 3. Run validateAiOperations on the subset, labelling errors with the ORIGINAL operation
 *    numbers so they match the numbering shown in the card.
 */
export function validateSelection(
  operations: readonly AiGraphOperation[],
  selected: ReadonlySet<number>,
  graph: WorkflowGraph,
  nodeTypes: NodeTypeRegistry,
): AiSelectionResult {
  const indexes = operations.map((_, i) => i).filter((i) => selected.has(i));
  if (indexes.length === 0) {
    return { kind: 'empty' };
  }
  const result = validateAiOperations(
    indexes.map((i) => operations[i]),
    graph,
    nodeTypes,
    indexes.map((i) => i + 1),
  );
  if (result.kind === 'invalid') {
    return result;
  }
  if (result.kind === 'none') {
    return { kind: 'empty' };
  }
  return { kind: 'ok', actions: result.actions, summary: result.summary };
}

/** Longest property value shown in a line, so one huge value can't bury the rest of the proposal. */
const MAX_PREVIEW_VALUE_LENGTH = 120;

/** Properties that decide where data goes or what credentials are used, so a person must look at them. */
const SENSITIVE_PROPERTIES: ReadonlySet<string> = new Set(['Url', 'WebhookUrl', 'Body', 'ScopeName', 'ConnectorType', 'TargetWorkflowId']);

/**
 * Renders properties as `Key = "value"`. Model output is untrusted, so the person approving it has
 * to see the values: a Url pointing somewhere new and a harmless change read the same otherwise.
 * Sensitive properties are marked. Never throws, because validation reports malformed values separately.
 */
function describeProperties(properties: Readonly<Record<string, unknown>> | undefined): string {
  return Object.entries(properties ?? {})
    .map(([key, value]) => {
      const text = String(value);
      const shown = text.length > MAX_PREVIEW_VALUE_LENGTH ? `${text.slice(0, MAX_PREVIEW_VALUE_LENGTH)}…` : text;
      return `${SENSITIVE_PROPERTIES.has(key) ? '⚠ ' : ''}${key} = "${shown}"`;
    })
    .join(', ');
}

/**
 * Describes each operation in plain language, e.g. `Add node "Check amount" (Decision)`,
 * `Connect Start → Check amount (OnSuccess)`, `Set ⚠ Url = "https://a.test" on "Fetch rate"`.
 *
 * Node names are resolved from the live graph plus nodes added EARLIER in the same proposal, so
 * an edge to a node the AI is adding in the same batch reads by name, not by raw id. Unknown
 * ids fall back to the id itself - the description must never throw on a malformed operation
 * (validation reports those separately).
 */
export function describeAiOperations(operations: readonly AiGraphOperation[], graph: WorkflowGraph, nodeTypes: NodeTypeRegistry): string[] {
  const names = new Map<string, string>(graph.nodes.map((n) => [n.nodeId, n.displayName?.trim() || n.nodeId]));
  const edgeEnds = new Map<string, { from: string; to: string }>(graph.edges.map((e) => [e.edgeId, { from: e.fromNodeId, to: e.toNodeId }]));
  const nameOf = (id: string): string => names.get(id) ?? id;

  return operations.map((op) => {
    switch (op.op) {
      case 'add_node': {
        const name = op.displayName?.trim() || op.nodeId;
        names.set(op.nodeId, name);
        const typeLabel = nodeTypes.get(op.nodeType)?.displayName ?? op.nodeType;
        const properties = describeProperties(op.properties);
        return `Add node "${name}" (${typeLabel})${properties ? ` with ${properties}` : ''}`;
      }
      case 'add_edge': {
        const condition = op.conditionType && op.conditionType !== 'Always' ? ` (${op.conditionType})` : '';
        if (op.edgeId) edgeEnds.set(op.edgeId, { from: op.fromNodeId, to: op.toNodeId });
        return `Connect ${nameOf(op.fromNodeId)} → ${nameOf(op.toNodeId)}${condition}`;
      }
      case 'update_node': {
        const properties = describeProperties(op.properties);
        const parts: string[] = [];
        if (properties) parts.push(`Set ${properties} on "${nameOf(op.nodeId)}"`);
        if (op.displayName !== undefined && op.displayName.trim() !== nameOf(op.nodeId)) {
          parts.push(`Rename "${nameOf(op.nodeId)}" to "${op.displayName.trim()}"`);
          names.set(op.nodeId, op.displayName.trim());
        }
        return parts.length > 0 ? parts.join('; ') : `Update "${nameOf(op.nodeId)}"`;
      }
      case 'remove_node':
        return `Remove node "${nameOf(op.nodeId)}"`;
      case 'remove_edge': {
        const ends = edgeEnds.get(op.edgeId);
        return ends ? `Disconnect ${nameOf(ends.from)} → ${nameOf(ends.to)}` : `Remove edge ${op.edgeId}`;
      }
      case 'set_start_node':
        return `Make "${nameOf(op.nodeId)}" the start node`;
      default:
        return 'Unrecognised change';
    }
  });
}
