// File: paletteGrouping.ts
// The one definition of "how the node-type list is searched and grouped", shared by NodePalette and
// AddNextNodeMenu so the two pickers can never disagree about section order or what a query
// matches. Pure (no React) so it is unit-tested directly.

import type { INodeTypeDefinition, NodeCategory } from './INodeTypeDefinition';
import type { NodeTypeRegistry } from './registry';

/** One titled section of the picker. */
export interface NodeTypeGroup {
  readonly title: string;
  readonly definitions: readonly INodeTypeDefinition[];
}

/** Section order. Unknown group titles sort after these, alphabetically. */
const GROUP_ORDER: readonly string[] = ['Actions', 'Logic', 'Human', 'Flow control'];

/** The section a definition falls under when it declares no paletteGroup of its own. */
const CATEGORY_FALLBACK_GROUP: Readonly<Record<NodeCategory, string>> = {
  action: 'Actions',
  decision: 'Logic',
  human: 'Human',
  control: 'Flow control',
};

/** The section title a definition is listed under. */
export function groupTitleOf(definition: INodeTypeDefinition): string {
  return definition.paletteGroup ?? CATEGORY_FALLBACK_GROUP[definition.category];
}

/**
 * True when a definition matches a search query.
 *
 * Steps:
 * 1. A blank query matches everything.
 * 2. Otherwise every whitespace-separated word must appear (case-insensitive) somewhere in the
 *    definition's display name, type id, sub-label or group title - so "wait" finds the timer and
 *    "flow join" finds the join, and typing a type id like "toolkit.http" works too.
 */
export function matchesQuery(definition: INodeTypeDefinition, query: string): boolean {
  const words = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) {
    return true;
  }
  const haystack = [definition.displayName, definition.typeId, definition.subLabel ?? '', groupTitleOf(definition)].join(' ').toLowerCase();
  return words.every((word) => haystack.includes(word));
}

/**
 * Filters the registry by `query` and groups what is left into ordered sections.
 *
 * Steps:
 * 1. Keep the definitions that match the query, preserving registry (construction) order.
 * 2. Bucket them by group title.
 * 3. Order the buckets by GROUP_ORDER, then any other titles alphabetically; empty buckets are dropped.
 */
export function groupNodeTypes(registry: NodeTypeRegistry, query: string): NodeTypeGroup[] {
  const buckets = new Map<string, INodeTypeDefinition[]>();
  for (const definition of registry.values()) {
    if (!matchesQuery(definition, query)) {
      continue;
    }
    const title = groupTitleOf(definition);
    const bucket = buckets.get(title);
    if (bucket) {
      bucket.push(definition);
    } else {
      buckets.set(title, [definition]);
    }
  }

  /** Orders a group by the palette's fixed order, with unknown groups last. */
  const rank = (title: string): number => {
    const index = GROUP_ORDER.indexOf(title);
    return index === -1 ? GROUP_ORDER.length : index;
  };

  return [...buckets.entries()]
    .sort(([a], [b]) => rank(a) - rank(b) || a.localeCompare(b))
    .map(([title, definitions]) => ({ title, definitions }));
}
