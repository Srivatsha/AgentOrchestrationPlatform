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
//      a reference is never guessed and a foreign id is never echoed back. Revised 2026-11-29 (review cycle 1): node types are tracked across the batch (add_node then update_node cannot bypass), the resolver fails closed with no lists, ids are recognised in braced/bare-hex/zero-width forms, and names are NFKC-normalized with format characters stripped.

import { generateCollisionFreeId, type AiGraphOperation } from './aiWorkflowEditParser';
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

/** A context with nothing in it. Used when the lists could not be built: every by-name property is then refused (fail closed). */
export const EMPTY_PROJECT_CONTEXT_DATA: ProjectContextData = { queues: [], agents: [], tools: [], connections: [], assets: [] };

const LIST_LABEL: Readonly<Record<'queue' | 'agent' | 'tool', string>> = { queue: 'work queue', agent: 'agent', tool: 'tool' };
const GUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const BARE_HEX_PATTERN = /^[0-9a-f]{32}$/i;
const FORMAT_CHARS = /\p{Cf}/gu;

/** Normalizes text for comparison and for id detection: NFKC (fullwidth and lookalike forms fold), format characters (zero-width, bidi) removed, trimmed. */
function normalizeText(raw: unknown): string {
  return String(raw).normalize('NFKC').replace(FORMAT_CHARS, '').trim();
}

/**
 * Returns the 32 lowercase hex digits of an id-shaped text, or null when it is not id-shaped.
 * Accepts the dashed GUID, braces or parentheses around it, and 32 bare hex digits, after normalizing (so zero-width characters do not hide one).
 */
function canonicalId(raw: unknown): string | null {
  const text = normalizeText(raw).replace(/^[{(]\s*/, '').replace(/\s*[})]$/, '').trim();
  if (GUID_PATTERN.test(text) || BARE_HEX_PATTERN.test(text)) return text.replace(/-/g, '').toLowerCase();
  return null;
}

/** True when the text has the shape of an id (see canonicalId). */
function looksLikeId(text: unknown): boolean {
  return canonicalId(text) !== null;
}

/** True when the text contains a GUID or a run of 12 or more hex digits (dashes, spaces and braces between digits allowed) anywhere: such a name is never echoed back or used for suggestions. */
function containsIdLikeRun(text: string): boolean {
  const compact = normalizeText(text);
  if (/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i.test(compact)) return true;
  return /[0-9a-f](?:[-\s{}()]*[0-9a-f]){11}/i.test(compact);
}

/** True when the text is made only of hex digits and id separators with at least 12 digits: never echoed back in a note. */
function isHexLike(text: string): boolean {
  const compact = normalizeText(text);
  return /^[0-9a-f\-\s{}()]+$/i.test(compact) && compact.replace(/[^0-9a-f]/gi, '').length >= 12;
}

/**
 * Makes a name safe to place in the context block.
 *
 * Steps:
 * 1. NFKC-normalize (fullwidth and lookalike forms fold to plain ones) and drop Unicode format characters (zero-width, bidi).
 * 2. Remove control characters (newlines and tabs become spaces, the rest vanish) and backticks.
 * 3. Replace the delimiter markers (the marker word, runs of two or more angle brackets) with a space, repeating until nothing changes,
 *    so a marker cannot be rebuilt from the pieces left around a removed one.
 * 4. Collapse whitespace, trim, and cap the length.
 * 5. A name that is empty afterwards, or is shaped like an id, becomes "" (callers drop it), so no id is ever listed or matched by name.
 */
export function sanitizeName(raw: string): string {
  let text = String(raw).normalize('NFKC').replace(FORMAT_CHARS, '');
  text = text.replace(/[\r\n\t\p{Zl}\p{Zp}\u0085]+/gu, ' ').replace(/[\u0000-\u001f\u007f-\u009f]/g, '').replace(/`/g, '');
  const marker = new RegExp(PROJECT_CONTEXT_MARKER, 'gi');
  for (let previous = ''; previous !== text;) {
    previous = text;
    text = text.replace(marker, ' ').replace(/<{2,}|>{2,}/g, ' ');
  }
  const result = text.replace(/\s+/g, ' ').trim().slice(0, MAX_NAME_LENGTH).trim();
  return looksLikeId(result) ? '' : result;
}

/** A category of the context: its label and its already-sanitized, non-empty entries. */
interface Category { readonly label: string; readonly entries: readonly string[] }

/** Renders one category line: the label, a count, the first `shown` quoted names and an "and N more" tail. */
function renderLine(category: Category, shown: number): string {
  const quoted = category.entries.slice(0, shown).map((n) => JSON.stringify(n));
  const more = category.entries.length - quoted.length;
  const head = `${category.label} (${category.entries.length}): `;
  return quoted.length === 0 ? `${head}and ${more} more` : `${head}${quoted.join(', ')}${more > 0 ? `, and ${more} more` : ''}`;
}

/** Sanitizes raw entries and drops the empty ones. */
function toCategory(label: string, raw: readonly string[]): Category | null {
  const entries = raw.map(sanitizeName).filter((n) => n !== '');
  return entries.length === 0 ? null : { label, entries };
}

/** Version label shown after an agent or tool name ("" when the name is unusable). */
function versionedLabel(item: ContextVersioned): string {
  const name = sanitizeName(item.name);
  if (name === '') return '';
  return item.publishedVersionNumber === null ? `${name} (no published version)` : `${name} (published v${item.publishedVersionNumber})`;
}

/** "name [type]" for a connection or an asset ("" when the name is unusable). */
function typedLabel(name: string, type: string): string {
  const clean = sanitizeName(name);
  return clean === '' ? '' : `${clean} [${sanitizeName(type)}]`;
}

/**
 * Builds the bounded, sanitized text block describing the open project's named things.
 *
 * Steps:
 * 1. One line per non-empty category, each name sanitized and quoted, at most 50 per category with an "and N more" count.
 * 2. If the whole text is still over 4000 characters, drop whole entries (always from the category whose line is longest) until it fits,
 *    so the cut falls on an entry boundary and never inside a quoted name.
 * @returns The text, or an empty string when there is nothing to say (the caller then sends no context).
 */
export function buildProjectContext(data: ProjectContextData): string {
  const categories = [
    toCategory('Work queues', data.queues.map((q) => q.name)),
    toCategory('Agents', data.agents.map(versionedLabel)),
    toCategory('Tools', data.tools.map(versionedLabel)),
    toCategory('Connections (approved for this project)', data.connections.map((c) => typedLabel(c.name, c.typeKey))),
    toCategory('Assets', data.assets.map((a) => typedLabel(a.name, a.assetType))),
  ].filter((c): c is Category => c !== null);
  const shown = categories.map((c) => Math.min(c.entries.length, MAX_ENTRIES_PER_CATEGORY));
  const render = (): string[] => categories.map((c, i) => renderLine(c, shown[i]));
  let lines = render();
  while (lines.join('\n').length > MAX_CONTEXT_LENGTH) {
    let longest = -1;
    lines.forEach((line, i) => { if (shown[i] > 0 && (longest < 0 || line.length > lines[longest].length)) longest = i; });
    if (longest < 0) break;
    shown[longest] -= 1;
    lines = render();
  }
  const text = lines.join('\n');
  return text.length > MAX_CONTEXT_LENGTH ? lines.slice(0, 1).join('\n') : text;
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

/** The id-bearing view of one list used for resolving. Names that sanitize to nothing are left out: they cannot be matched by name. */
interface Candidate { readonly id: string; readonly name: string; readonly item: ContextVersioned | null }

/** The candidates of a primary list (queue, agent or tool). */
function candidatesFor(list: 'queue' | 'agent' | 'tool', data: ProjectContextData): Candidate[] {
  const all: Candidate[] = list === 'queue'
    ? data.queues.map((q) => ({ id: q.id, name: sanitizeName(q.name), item: null }))
    : (list === 'agent' ? data.agents : data.tools).map((s) => ({ id: s.id, name: sanitizeName(s.name), item: s }));
  return all.filter((c) => c.name !== '');
}

/** The union of every mapped property: used for a node whose type cannot be determined, so nothing mapped can slip through. */
const UNION_MAPPING: Readonly<Record<string, NamedList>> = Object.assign({}, ...Object.values(NAMED_REFERENCE_TABLE));

/** What the resolver knows of one node: its type and the properties it will have once the batch so far is applied. */
interface TrackedNode { readonly type: string; readonly props: Readonly<Record<string, string>> }

/**
 * Resolves the by-name properties of the proposed operations against this project's own lists. Fails closed: with no lists
 * (a failed load, no project) every mapped property is refused.
 *
 * Steps:
 * 1. Walk the operations in order, tracking each node's type and properties: the live graph's nodes, plus nodes this batch adds
 *    (under the id the validator will actually give them, collision renames included) and minus ones it removes. update_node is
 *    resolved against the TRACKED type, never against a type the operation claims; a node of unknown type gets every mapped key
 *    checked (the union of the table).
 * 2. For each add_node / update_node, look each property up in NAMED_REFERENCE_TABLE (key case ignored); others are left alone.
 * 3. A primary reference (queue, agent, tool): an id-shaped value (dashed, braced or bare hex, zero-width characters ignored) is
 *    accepted only when it equals one of this project's own ids; otherwise the name is matched on its normalized form against the list.
 *    Exactly one match: the value becomes that item's id. Zero or several, or a value that is not text: the property is dropped and a
 *    plain refusal is noted. A foreign id, or any hex-like text, is never echoed.
 * 4. A version reference (agentVersion, toolVersion): resolved from the agent or tool chosen in the same operation (or, for update_node,
 *    the node's tracked pin). It accepts "v3", "3", "latest published" or empty only when that is the item's newest Published version;
 *    an id only when it equals that version's id. Anything else is refused.
 * 5. update_node that changes the agent or tool without naming a version clears the node's old version pin.
 * 6. Return new operations (inputs are not mutated) and the notes, in operation order.
 * @param operations The model's proposal.
 * @param data This project's own lists (ids included, never sent anywhere).
 * @param graph The live graph, the starting point of the node tracking.
 */
export function resolveNamedReferences(operations: readonly AiGraphOperation[], data: ProjectContextData, graph: WorkflowGraph): ResolveResult {
  const notes: ReferenceNote[] = [];
  const tracked = new Map<string, TrackedNode>(graph.nodes.map((n) => [n.nodeId, { type: n.nodeType, props: { ...n.properties } }]));
  const idRemap = new Map<string, string>();

  /** Resolves one operation's mapped properties; returns the new property bag. */
  function resolveProperties(properties: Record<string, unknown>, mapping: Readonly<Record<string, NamedList>>, existing: Readonly<Record<string, string>>, operationIndex: number, isUpdate: boolean): Record<string, unknown> {
    const note = (kind: ReferenceNote['kind'], text: string): void => { notes.push({ operationIndex, kind, text }); };
    const next: Record<string, unknown> = { ...properties };
    const originalKeys = new Set<string>();

    // Fold key case onto the mapped key, so "queueid" cannot carry a value past the resolver.
    const exactKey = new Map(Object.keys(mapping).map((k) => [k.toLowerCase(), k]));
    for (const key of Object.keys(next)) {
      const mapped = exactKey.get(key.toLowerCase());
      if (mapped === undefined || mapped === key) continue;
      const value = next[key];
      delete next[key];
      if (!(mapped in next)) next[mapped] = value;
    }
    for (const key of Object.keys(next)) originalKeys.add(key);

    const asText = (value: unknown): string | null => (typeof value === 'string' ? value : null);

    // Pass 1: primary references first, so version references can use what was just resolved.
    const resolvedPrimary: Record<string, Candidate | null> = {};
    for (const [key, list] of Object.entries(mapping)) {
      if (list === 'agentVersion' || list === 'toolVersion' || !(key in next)) continue;
      const text = asText(next[key]);
      delete next[key];
      const label = LIST_LABEL[list];
      if (text === null) { resolvedPrimary[list] = null; note('refused', `I couldn't read the ${label} value as text, so I left it empty.`); continue; }
      const rawValue = text.trim();
      if (rawValue === '') { resolvedPrimary[list] = null; continue; }
      const candidates = candidatesFor(list, data);
      const wantedId = canonicalId(rawValue);
      if (wantedId !== null) {
        const own = candidates.find((c) => canonicalId(c.id) === wantedId);
        if (own) { next[key] = own.id; resolvedPrimary[list] = own; note('resolved', `${capitalize(label)}: "${own.name}"`); }
        else { resolvedPrimary[list] = null; note('refused', `That ${label} doesn't belong to this project, so I left it empty. Pick it by hand.`); }
        continue;
      }
      const wanted = sanitizeName(rawValue);
      const matches = wanted === '' ? [] : candidates.filter((c) => c.name.toLowerCase() === wanted.toLowerCase());
      if (matches.length === 1) {
        next[key] = matches[0].id;
        resolvedPrimary[list] = matches[0];
        note('resolved', `${capitalize(label)}: "${matches[0].name}"`);
      } else if (matches.length > 1) {
        resolvedPrimary[list] = null;
        note('refused', `More than one ${label} is called "${wanted}"; rename one or pick it by hand. I left it empty.`);
      } else {
        resolvedPrimary[list] = null;
        if (wanted === '' || isHexLike(wanted) || isHexLike(rawValue) || containsIdLikeRun(wanted) || containsIdLikeRun(rawValue)) {
          note('refused', `I couldn't find ${article(label)} ${label} with that name in this project. I left it empty.`);
        } else {
          const close = closeNames(wanted, candidates.map((c) => c.name));
          note('refused', `I couldn't find ${article(label)} ${label} called "${wanted}" in this project.${close.length > 0 ? ` Did you mean ${close.map((c) => `"${c}"`).join(', ')}?` : ''} I left it empty.`);
        }
      }
    }

    // Pass 2: version references.
    for (const [key, list] of Object.entries(mapping)) {
      if ((list !== 'agentVersion' && list !== 'toolVersion') || !(key in next)) continue;
      const primaryList = list === 'agentVersion' ? 'agent' : 'tool';
      const primaryKey = Object.keys(mapping).find((k) => mapping[k] === primaryList) ?? '';
      const text = asText(next[key]);
      delete next[key];
      const label = LIST_LABEL[primaryList];
      let target: Candidate | null | undefined = resolvedPrimary[primaryList];
      if (target === undefined) {
        const pinned = canonicalId(existing[primaryKey] ?? '');
        target = pinned === null ? null : candidatesFor(primaryList, data).find((c) => canonicalId(c.id) === pinned) ?? null;
      }
      const versionId = target?.item?.publishedVersionId ?? null;
      const versionNumber = target?.item?.publishedVersionNumber ?? null;
      if (!target || !versionId) {
        note('refused', `I couldn't set the ${label} version: the ${label} is not chosen or has no published version. I left it empty.`);
        continue;
      }
      if (text === null) { note('refused', `I couldn't read the ${label} version as text, so I left it empty.`); continue; }
      const rawValue = text.trim();
      const lowered = rawValue.toLowerCase();
      const isLatestLabel = lowered === '' || /^(latest|latest published|published)$/.test(lowered) || lowered.replace(/^v/, '') === String(versionNumber);
      const isOwnId = canonicalId(rawValue) !== null && canonicalId(rawValue) === canonicalId(versionId);
      if (isLatestLabel || isOwnId) {
        next[key] = versionId;
        note('resolved', `${capitalize(label)} version: "${target.name}" v${versionNumber} (published)`);
      } else {
        note('refused', `I couldn't use that ${label} version: only the newest published one ("${target.name}" v${versionNumber}) can be set by name. I left it empty.`);
      }
    }

    // A changed agent or tool must not keep the previous one's version pin.
    if (isUpdate) {
      for (const [versionKey, list] of Object.entries(mapping)) {
        if (list !== 'agentVersion' && list !== 'toolVersion') continue;
        const primaryList = list === 'agentVersion' ? 'agent' : 'tool';
        const primaryKey = Object.keys(mapping).find((k) => mapping[k] === primaryList) ?? '';
        const changed = typeof next[primaryKey] === 'string' && canonicalId(next[primaryKey]) !== canonicalId(existing[primaryKey] ?? '');
        if (changed && !originalKeys.has(versionKey) && (existing[versionKey] ?? '') !== '') {
          next[versionKey] = '';
          note('resolved', `${capitalize(LIST_LABEL[primaryList])} changed, so its version was cleared; pick the version again.`);
        }
      }
    }
    return next;
  }

  const out = operations.map((operation, operationIndex): AiGraphOperation => {
    if (typeof operation !== 'object' || operation === null) return operation;
    if (operation.op === 'remove_node') {
      tracked.delete(idRemap.get(operation.nodeId) ?? operation.nodeId);
      return operation;
    }
    if (operation.op !== 'add_node' && operation.op !== 'update_node') return operation;

    const rawProperties = operation.properties;
    const hasBag = typeof rawProperties === 'object' && rawProperties !== null && !Array.isArray(rawProperties);
    if (operation.op === 'add_node') {
      const type = typeof operation.nodeType === 'string' ? operation.nodeType : null;
      // A type that matches the table only when case is ignored (for example "Queue.Add_Item") fails closed: every mapped key is checked.
      const nearMiss = type !== null && !Object.hasOwn(NAMED_REFERENCE_TABLE, type) && Object.keys(NAMED_REFERENCE_TABLE).some((k) => k.toLowerCase() === type.toLowerCase());
      const mapping = type === null || nearMiss ? UNION_MAPPING : Object.hasOwn(NAMED_REFERENCE_TABLE, type) ? NAMED_REFERENCE_TABLE[type] : undefined;
      const resolved = hasBag && mapping ? resolveProperties(rawProperties as Record<string, unknown>, mapping, {}, operationIndex, false) : rawProperties;
      if (typeof operation.nodeId === 'string' && operation.nodeId !== '' && type !== null) {
        const appliedId = tracked.has(operation.nodeId) ? generateCollisionFreeId(new Set(tracked.keys()), operation.nodeId) : operation.nodeId;
        idRemap.set(operation.nodeId, appliedId);
        const props = Object.fromEntries(Object.entries(resolved ?? {}).filter(([, v]) => typeof v === 'string')) as Record<string, string>;
        tracked.set(appliedId, { type, props });
      }
      return resolved === rawProperties ? operation : { ...operation, properties: resolved as Record<string, string> };
    }

    const appliedId = idRemap.get(operation.nodeId) ?? operation.nodeId;
    const node = tracked.get(appliedId);
    // The tracked type decides, never a nodeType the operation itself might carry; an operation that claims one, or a node of unknown type, gets every mapped key checked.
    const claimsAType = (operation as { nodeType?: unknown }).nodeType !== undefined;
    const mapping = node === undefined || claimsAType ? UNION_MAPPING : Object.hasOwn(NAMED_REFERENCE_TABLE, node.type) ? NAMED_REFERENCE_TABLE[node.type] : undefined;
    const resolved = hasBag && mapping ? resolveProperties(rawProperties as Record<string, unknown>, mapping, node?.props ?? {}, operationIndex, true) : rawProperties;
    if (node !== undefined && resolved !== undefined && hasBag) {
      const props = { ...node.props };
      for (const [k, v] of Object.entries(resolved)) if (typeof v === 'string') props[k] = v;
      tracked.set(appliedId, { type: node.type, props });
    }
    return resolved === rawProperties ? operation : { ...operation, properties: resolved as Record<string, string> };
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
