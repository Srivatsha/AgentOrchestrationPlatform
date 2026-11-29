// File: projectContext.ts
// Added 2026-11-29 (build-capability-catalog-and-assistant, 17e "Studio assistant works by name").
// Pure logic, no React and no network. Two halves:
//   1. buildProjectContext: turns the names of the open project's work queues, agents, tools, approved
//      connections and assets into a short, bounded, sanitized text block that is sent with each chat turn so
//      the assistant can refer to things BY NAME. The block never holds an id, a value, a vault name, SQL text,
//      a host or a login: the input type simply has no field for them (connections carry name and engine type
//      only, assets name and type only), and every name is sanitized so it cannot act as an instruction, close the
//      delimiter or open a code fence.
//   2. resolveNamedReferences: after the model proposes operations, replaces each by-name reference (for example
//      QueueId = "Invoices") with that item's id from THIS project's own list, or drops the property and says why.
//      An id the model writes itself is accepted only when it is one of this project's own ids. Resolve or refuse:
//      a reference is never guessed and a foreign id is never echoed back.

import type { AiGraphOperation } from './aiWorkflowEditParser';
import type { WorkflowGraph } from '../types';

/** The delimiter words the server wraps the block in; neutralized inside names so a name cannot close the block. */
export const PROJECT_CONTEXT_MARKER = 'PROJECT_CONTEXT';
/** Longest a sanitized name may be. */
export const MAX_NAME_LENGTH = 60;
/** Most entries listed per category; the rest are counted ("and N more"). */
export const MAX_ENTRIES_PER_CATEGORY = 50;
/** Longest the whole block may be. */
export const MAX_CONTEXT_LENGTH = 4000;

/** A work queue of the open project. The id is used only for resolving; it is never written into the context. */
export interface ContextQueue { readonly id: string; readonly name: string }
/** An agent or tool of the open project (or tenant-wide) with its newest Published version, for resolving only. */
export interface ContextVersioned {
  readonly id: string;
  readonly name: string;
  readonly publishedVersionId: string | null;
  readonly publishedVersionNumber: number | null;
}
/** An approved connection: name and engine type only. */
export interface ContextConnection { readonly name: string; readonly typeKey: string }
/** An asset: name and type only. */
export interface ContextAsset { readonly name: string; readonly assetType: string }

/** Everything the Console knows about the open project's named things. A category that failed to load is empty. */
export interface ProjectContextData {
  readonly queues: readonly ContextQueue[];
  readonly agents: readonly ContextVersioned[];
  readonly tools: readonly ContextVersioned[];
  readonly connections: readonly ContextConnection[];
  readonly assets: readonly ContextAsset[];
}

/** The lists a by-name property can be resolved against. */
export type NamedList = 'queue' | 'agent' | 'agentVersion' | 'tool' | 'toolVersion';

/**
 * Data table: which node type's property is picked by name, and which list resolves it.
 * Keys are the real property keys of the node types (NodeTypeDescriptorCatalog / the Console registry).
 * No node type has a connection property today; add its row here when one does.
 */
export const NAMED_REFERENCE_TABLE: Readonly<Record<string, Readonly<Record<string, NamedList>>>> = {
  'queue.add_item': { QueueId: 'queue' },
  'queue.read_items': { QueueId: 'queue' },
  'agent.invoke': { AgentId: 'agent', AgentVersionId: 'agentVersion' },
  'tool.run': { ToolId: 'tool', ToolVersionId: 'toolVersion' },
};

const LIST_LABEL: Readonly<Record<'queue' | 'agent' | 'tool', string>> = { queue: 'work queue', agent: 'agent', tool: 'tool' };
const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** True when the text has the shape of a GUID. */
function looksLikeId(text: string): boolean {
  return GUID_PATTERN.test(text.trim());
}

/**
 * Makes a name safe to place in the context block.
 *
 * Steps:
 * 1. Remove control characters (newlines and tabs become spaces, the rest vanish) and backticks.
 * 2. Remove the delimiter markers (angle-bracket triples and the marker word).
 * 3. Collapse whitespace, trim, and cap the length.
 */
export function sanitizeName(raw: string): string {
  const spaced = String(raw).replace(/[\r\n\t\u2028\u2029]+/g, ' ').replace(/[\u0000-\u001f\u007f-\u009f]/g, '');
  const noMarkers = spaced
    .replace(/`/g, '')
    .replace(/<{2,}|>{2,}/g, '')
    .replace(new RegExp(PROJECT_CONTEXT_MARKER, 'gi'), '');
  return noMarkers.replace(/\s+/g, ' ').trim().slice(0, MAX_NAME_LENGTH).trim();
}

/** Renders one category line: the label, a count, the quoted names (capped) and an "and N more" tail. */
function categoryLine(label: string, entries: readonly string[]): string | null {
  const names = entries.map(sanitizeName).filter((n) => n !== '');
  if (names.length === 0) return null;
  const shown = names.slice(0, MAX_ENTRIES_PER_CATEGORY).map((n) => JSON.stringify(n));
  const more = names.length - shown.length;
  return `${label} (${names.length}): ${shown.join(', ')}${more > 0 ? `, and ${more} more` : ''}`;
}

/** Version label shown after an agent or tool name. */
function versionedLabel(item: ContextVersioned): string {
  const name = sanitizeName(item.name);
  return item.publishedVersionNumber === null ? `${name} (no published version)` : `${name} (published v${item.publishedVersionNumber})`;
}

/**
 * Builds the bounded, sanitized text block describing the open project's named things.
 *
 * Steps:
 * 1. One line per non-empty category, each name sanitized and quoted, at most 50 per category with an "and N more" count.
 * 2. Join the lines and cap the whole text at 4000 characters.
 * @returns The text, or an empty string when there is nothing to say (the caller then sends no context).
 */
export function buildProjectContext(data: ProjectContextData): string {
  const lines = [
    categoryLine('Work queues', data.queues.map((q) => q.name)),
    categoryLine('Agents', data.agents.map(versionedLabel)),
    categoryLine('Tools', data.tools.map(versionedLabel)),
    categoryLine('Connections (approved for this project)', data.connections.map((c) => `${c.name} [${sanitizeName(c.typeKey)}]`)),
    categoryLine('Assets', data.assets.map((a) => `${a.name} [${sanitizeName(a.assetType)}]`)),
  ].filter((l): l is string => l !== null);
  const text = lines.join('\n');
  return text.length > MAX_CONTEXT_LENGTH ? text.slice(0, MAX_CONTEXT_LENGTH - 1) + '…' : text;
}

/** One line for the proposal card about a reference the resolver handled. */
export interface ReferenceNote {
  /** Index of the operation in the proposal. */
  readonly operationIndex: number;
  readonly kind: 'resolved' | 'refused';
  readonly text: string;
}

/** The operations after resolution plus what the author should be told. */
export interface ResolveResult {
  readonly operations: readonly AiGraphOperation[];
  readonly notes: readonly ReferenceNote[];
}

/** Levenshtein distance, for "did you mean" (names are at most 60 characters). */
function editDistance(a: string, b: string): number {
  const row = Array.from({ length: b.length + 1 }, (_, i) => i);
  for (let i = 1; i <= a.length; i += 1) {
    let prev = row[0];
    row[0] = i;
    for (let j = 1; j <= b.length; j += 1) {
      const tmp = row[j];
      row[j] = Math.min(row[j] + 1, row[j - 1] + 1, prev + (a[i - 1] === b[j - 1] ? 0 : 1));
      prev = tmp;
    }
  }
  return row[b.length];
}

/** Up to three listed names close to `wanted` (substring either way, or a small edit distance), nearest first. */
function closeNames(wanted: string, names: readonly string[]): string[] {
  const w = wanted.toLowerCase();
  const limit = Math.max(2, Math.floor(w.length * 0.3));
  return names
    .map((n) => ({ n, lower: n.toLowerCase() }))
    .map((c) => ({ n: c.n, d: c.lower.includes(w) || w.includes(c.lower) ? 0 : editDistance(w, c.lower) }))
    .filter((c) => c.d <= limit)
    .sort((x, y) => x.d - y.d)
    .slice(0, 3)
    .map((c) => c.n);
}

/** The id-bearing view of one list used for resolving. */
interface Candidate { readonly id: string; readonly name: string; readonly item: ContextVersioned | null }

/** The candidates of a primary list (queue, agent or tool). */
function candidatesFor(list: 'queue' | 'agent' | 'tool', data: ProjectContextData): Candidate[] {
  if (list === 'queue') return data.queues.map((q) => ({ id: q.id, name: sanitizeName(q.name), item: null }));
  const source = list === 'agent' ? data.agents : data.tools;
  return source.map((s) => ({ id: s.id, name: sanitizeName(s.name), item: s }));
}

/**
 * Resolves the by-name properties of the proposed operations against this project's own lists.
 *
 * Steps:
 * 1. For each add_node / update_node, look each property up in NAMED_REFERENCE_TABLE; others are left alone.
 * 2. A primary reference (queue, agent, tool): a GUID-shaped value is accepted only when it equals one of this
 *    project's own ids; otherwise the name is matched, trimmed and case-insensitively, against the list.
 *    Exactly one match: the value becomes that item's id. Zero or several: the property is dropped and a plain
 *    refusal is noted (with up to three close names for zero matches). A foreign id is never echoed.
 * 3. A version reference (agentVersion, toolVersion): resolved from the agent or tool chosen in the same operation
 *    (or, for update_node, the node's existing pin). It accepts "v3", "3", "latest published" or empty only when that
 *    is the item's newest Published version; a GUID only when it equals that version's id. Anything else is refused.
 * 4. Return new operations (inputs are not mutated) and the notes, in operation order.
 * @param operations The model's proposal.
 * @param data This project's own lists (ids included, never sent anywhere).
 * @param graph The live graph, to read an existing node's pinned agent or tool for update_node.
 */
export function resolveNamedReferences(operations: readonly AiGraphOperation[], data: ProjectContextData, graph: WorkflowGraph): ResolveResult {
  const notes: ReferenceNote[] = [];
  const out = operations.map((operation, operationIndex) => {
    if ((operation.op !== 'add_node' && operation.op !== 'update_node') || !operation.properties || typeof operation.properties !== 'object') return operation;
    const nodeType = operation.op === 'add_node' ? operation.nodeType : graph.nodes.find((n) => n.nodeId === operation.nodeId)?.nodeType;
    const mapping = nodeType ? NAMED_REFERENCE_TABLE[nodeType] : undefined;
    if (!mapping) return operation;

    const existing = operation.op === 'update_node' ? graph.nodes.find((n) => n.nodeId === operation.nodeId)?.properties ?? {} : {};
    const next: Record<string, string> = { ...operation.properties };
    const note = (kind: ReferenceNote['kind'], text: string): void => { notes.push({ operationIndex, kind, text }); };

    // Pass 1: primary references first, so version references can use what was just resolved.
    const resolvedPrimary: Record<string, Candidate | null> = {};
    for (const [key, list] of Object.entries(mapping)) {
      if (list === 'agentVersion' || list === 'toolVersion' || !(key in next)) continue;
      const rawValue = typeof next[key] === 'string' ? next[key].trim() : '';
      delete next[key];
      if (rawValue === '') { resolvedPrimary[list] = null; continue; }
      const label = LIST_LABEL[list];
      const candidates = candidatesFor(list, data);
      if (looksLikeId(rawValue)) {
        const own = candidates.find((c) => c.id.toLowerCase() === rawValue.toLowerCase());
        if (own) { next[key] = own.id; resolvedPrimary[list] = own; note('resolved', `${capitalize(label)}: "${own.name}"`); }
        else { resolvedPrimary[list] = null; note('refused', `That ${label} doesn't belong to this project, so I left it empty. Pick it by hand.`); }
        continue;
      }
      const wanted = sanitizeName(rawValue);
      const matches = candidates.filter((c) => c.name.toLowerCase() === wanted.toLowerCase());
      if (matches.length === 1) {
        next[key] = matches[0].id;
        resolvedPrimary[list] = matches[0];
        note('resolved', `${capitalize(label)}: "${matches[0].name}"`);
      } else if (matches.length > 1) {
        resolvedPrimary[list] = null;
        note('refused', `More than one ${label} is called "${wanted}"; rename one or pick it by hand. I left it empty.`);
      } else {
        resolvedPrimary[list] = null;
        const close = closeNames(wanted, candidates.map((c) => c.name));
        note('refused', `I couldn't find ${article(label)} ${label} called "${wanted}" in this project.${close.length > 0 ? ` Did you mean ${close.map((c) => `"${c}"`).join(', ')}?` : ''} I left it empty.`);
      }
    }

    // Pass 2: version references.
    for (const [key, list] of Object.entries(mapping)) {
      if ((list !== 'agentVersion' && list !== 'toolVersion') || !(key in next)) continue;
      const primaryList = list === 'agentVersion' ? 'agent' : 'tool';
      const primaryKey = Object.keys(mapping).find((k) => mapping[k] === primaryList) ?? '';
      const rawValue = typeof next[key] === 'string' ? next[key].trim() : '';
      delete next[key];
      const label = LIST_LABEL[primaryList];
      const fromPrimary = resolvedPrimary[primaryList];
      let target: Candidate | null | undefined = fromPrimary;
      if (target === undefined) {
        const pinned = (existing[primaryKey] ?? '').trim().toLowerCase();
        target = candidatesFor(primaryList, data).find((c) => c.id.toLowerCase() === pinned) ?? null;
      }
      const versionId = target?.item?.publishedVersionId ?? null;
      const versionNumber = target?.item?.publishedVersionNumber ?? null;
      if (!target || !versionId) {
        note('refused', `I couldn't set the ${label} version: the ${label} is not chosen or has no published version. I left it empty.`);
        continue;
      }
      const lowered = rawValue.toLowerCase();
      const isLatestLabel = lowered === '' || /^(latest|latest published|published)$/.test(lowered) || lowered.replace(/^v/, '') === String(versionNumber);
      const isOwnId = looksLikeId(rawValue) && rawValue.toLowerCase() === versionId.toLowerCase();
      if (isLatestLabel || isOwnId) {
        next[key] = versionId;
        note('resolved', `${capitalize(label)} version: "${target.name}" v${versionNumber} (published)`);
      } else {
        note('refused', `I couldn't use that ${label} version: only the newest published one ("${target.name}" v${versionNumber}) can be set by name. I left it empty.`);
      }
    }
    return { ...operation, properties: next };
  });
  return { operations: out, notes };
}

/** Upper-cases the first letter. */
function capitalize(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}

/** "a" or "an" for the label. */
function article(label: string): string {
  return /^[aeiou]/i.test(label) ? 'an' : 'a';
}
