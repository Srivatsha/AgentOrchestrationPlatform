/**
 * File: permissionGroups.ts
 * Pure helpers for the Personas page's "Personas and permissions" grid: a permission code's area is the text before its first
 * dot (`workflows.author` is in `workflows`), shown under a friendly group name. Known prefixes map to a name (singular
 * spellings too); an unknown prefix is shown capitalised, so a new permission area never breaks or hides.
 */

/** Friendly group names for the code prefixes the platform uses today. */
const AREA_NAMES: Readonly<Record<string, string>> = {
  agent: 'Agents',
  agents: 'Agents',
  tool: 'Tools',
  tools: 'Tools',
  workflow: 'Workflows',
  workflows: 'Workflows',
  run: 'Runs',
  runs: 'Runs',
  approval: 'Approvals',
  approvals: 'Approvals',
  artifact: 'Artifacts',
  artifacts: 'Artifacts',
  asset: 'Assets',
  assets: 'Assets',
  connector: 'Connectors',
  connectors: 'Connectors',
  credentials: 'Credentials',
  intake: 'Intake',
  llm: 'AI models',
  project: 'Projects',
  projects: 'Projects',
  queue: 'Queues',
  queues: 'Queues',
  usage: 'Usage',
  persona: 'Admin',
  personas: 'Admin',
  user: 'Admin',
  users: 'Admin',
  admin: 'Admin',
};

/** One group of permission codes under a shared heading. */
export interface PermissionGroup {
  /** The heading shown above the group's columns. */
  readonly title: string;
  /** The group's codes, sorted. */
  readonly codes: readonly string[];
}

/**
 * Names the area of a permission code.
 * @param code A permission code such as `workflows.author`.
 * @returns The friendly group name, or the capitalised prefix when it is not a known one.
 */
export function areaTitle(code: string): string {
  const prefix = code.split('.')[0] ?? code;
  return AREA_NAMES[prefix.toLowerCase()] ?? prefix.charAt(0).toUpperCase() + prefix.slice(1);
}

/**
 * The part of a code under its group heading, for a column label.
 * @param code A permission code.
 * @returns The text after the first dot (`manage`, `hosts.manage`), or the whole code when it has no dot.
 */
export function codeLabel(code: string): string {
  const i = code.indexOf('.');
  return i < 0 ? code : code.slice(i + 1);
}

/**
 * Groups permission codes by area.
 * @param codes Every code to show (duplicates are ignored).
 * @returns Groups ordered by title, each with its codes sorted; codes of different prefixes that share a title (users and personas under Admin) sit together.
 * @remarks Steps: de-duplicate, bucket by {@link areaTitle}, sort buckets by title and codes alphabetically.
 */
export function groupPermissions(codes: readonly string[]): PermissionGroup[] {
  const buckets = new Map<string, string[]>();
  for (const code of new Set(codes)) {
    const title = areaTitle(code);
    buckets.set(title, [...(buckets.get(title) ?? []), code]);
  }
  return [...buckets.entries()]
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([title, list]) => ({ title, codes: [...list].sort() }));
}
