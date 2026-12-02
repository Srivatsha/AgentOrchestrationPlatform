// File: capabilityLinks.ts
// Added 2026-12-02 (build-capabilities-17d). The ONE place Studio decides, for an agent step, what its pinned agent version "can use" and
// whether this project has an approved link to each connection that use needs. Both the inspector's "Can use" list and the validate step
// read the same `CapabilityUseItem`s, so they cannot disagree: a missing link shows as a warning in the list and as the same warning (same
// sentence) in the Validation panel.
//
// A missing link is a WARNING, never a blocking issue. The server has no publish-time rule for it: a link is checked when the agent step runs
// (PROJECT_NOT_LINKED fails the step), and a link can be approved after a workflow is published, so Studio tells the author early without
// stopping them. No capability name, operation or connection is listed here: names come from the server's capability list and the connections routes.
//
// The link states: `approved` (the project has an approved link), `waiting` (a request is waiting for approval), `missing` (no link),
// `unknown` (no project is selected, or the project's links could not be read: nothing is claimed), `none` (a capability that uses no connection).

import { AGENT_INVOKE_TYPE_ID, AGENT_VERSION_ID_KEY } from '../nodeTypes/agentInvokeNodeType';
import type { ValidationIssue, WorkflowGraph } from '../types';

/** Where a connection stands for the project the workflow runs in. */
export type CapabilityLinkState = 'approved' | 'waiting' | 'missing' | 'unknown' | 'none';

/** One line of an agent step's "Can use" list: a capability on its fixed connection, with the link state. */
export interface CapabilityUseItem {
  readonly capabilityKey: string;
  /** The capability's name from the server's list (the key when the list does not know it). */
  readonly capabilityName: string;
  /** The connection id, or null for a capability that uses none. */
  readonly connectionId: string | null;
  /** The connection's name, or null when it cannot be named (no permission to list connections). */
  readonly connectionName: string | null;
  readonly link: CapabilityLinkState;
}

/** What the inspector and the validator share: the items per pinned agent version (lower-case version id). A version missing from the map is not known yet. */
export interface CapabilityUseModel {
  readonly byVersion: ReadonlyMap<string, readonly CapabilityUseItem[]>;
}

/** The validation code of a missing or waiting link. */
export const CAPABILITY_NOT_LINKED_CODE = 'CAPABILITY_CONNECTION_NOT_LINKED';

/**
 * Words the link warning for one item.
 * @param item An item whose link is `missing` or `waiting`.
 * @returns "This project has no approved link to Vendor Portal." (with a note when a request is already waiting for approval).
 */
export function linkWarningText(item: CapabilityUseItem): string {
  const name = item.connectionName ?? 'this connection';
  const base = `This project has no approved link to ${name}.`;
  return item.link === 'waiting' ? `${base} A request is waiting for approval.` : base;
}

/** True when the item needs the author's attention (no approved link). */
export function needsLink(item: CapabilityUseItem): boolean {
  return item.link === 'missing' || item.link === 'waiting';
}

/**
 * Warns about connections an agent step's capabilities use that the project has no approved link to.
 * @param graph The graph.
 * @param model What each pinned version can use, or undefined when not known (then nothing is reported).
 * @returns One CAPABILITY_CONNECTION_NOT_LINKED warning per (step, connection) with no approved link.
 * @remarks Steps: for each agent step with a pinned version the model knows, take that version's items; report each whose link is missing or waiting, with the same sentence the Can use list shows; never report an unknown link.
 */
export function capabilityLinkWarnings(graph: WorkflowGraph, model: CapabilityUseModel | undefined): ValidationIssue[] {
  if (!model) return [];
  const issues: ValidationIssue[] = [];
  for (const node of graph.nodes) {
    if (node.nodeType !== AGENT_INVOKE_TYPE_ID) continue;
    const versionId = (node.properties[AGENT_VERSION_ID_KEY] ?? '').trim().toLowerCase();
    if (versionId === '') continue;
    for (const item of model.byVersion.get(versionId) ?? []) {
      if (needsLink(item)) issues.push({ severity: 'warning', code: CAPABILITY_NOT_LINKED_CODE, message: linkWarningText(item), nodeId: node.nodeId });
    }
  }
  return issues;
}
